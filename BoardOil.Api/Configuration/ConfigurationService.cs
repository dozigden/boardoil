using BoardOil.Abstractions.DataAccess;
using BoardOil.Abstractions.Configuration;
using BoardOil.Services.Jobs;
using BoardOil.Contracts.Configuration;
using BoardOil.Contracts.Common;
using BoardOil.Data.Abstractions.Configuration;
using BoardOil.Data.Abstractions.Entities;
using BoardOil.Abstractions.OAuth;
using BoardOil.Api.OAuth;

namespace BoardOil.Api.Configuration;

public sealed class ConfigurationService(
    JwtAuthOptions jwtOptions,
    OAuthTokenAuditCaptureState oauthTokenAuditCaptureState,
    IDbContextScopeFactory scopeFactory,
    IAppSettingRepository appSettingRepository,
    ISystemTimeZoneService timeZones,
    SchedulingGate schedulingGate) : IConfigurationService
{
    private const string McpPublicBaseUrlKey = "mcp_public_base_url";

    public async Task<ApiResult<ConfigurationDto>> GetConfigurationAsync()
    {
        using var scope = scopeFactory.CreateReadOnly();
        var mcpPublicBaseUrl = await ReadMcpPublicBaseUrlAsync();
        var timeZone = await timeZones.GetAsync();
        return CreateConfigurationDto(mcpPublicBaseUrl, timeZone.Data!.SystemTimeZoneId);
    }

    public async Task<ApiResult<ConfigurationDto>> UpdateConfigurationAsync(UpdateConfigurationRequest request)
    {
        var normalisedBaseUrlResult = NormaliseMcpPublicBaseUrl(request.McpPublicBaseUrl);
        if (!normalisedBaseUrlResult.Success)
        {
            var error = normalisedBaseUrlResult.Error!;
            return error with { ValidationErrors = new() { ["mcpPublicBaseUrl"] = [error.Message] } };
        }

        var timeZoneError = timeZones.Validate(request.SystemTimeZoneId);
        if (timeZoneError is not null)
        {
            return timeZoneError with { ValidationErrors = new() { ["systemTimeZoneId"] = [timeZoneError.Message] } };
        }

        using var coordination = await schedulingGate.EnterAsync(CancellationToken.None);
        using var scope = scopeFactory.Create(DbContextScopeOption.ForceCreateNew);
        var existingSetting = await appSettingRepository.GetByKeyAsync(McpPublicBaseUrlKey);
        var existingOAuthDiagnosticsSetting = await appSettingRepository.GetByKeyAsync(
            OAuthTokenAuditCaptureState.SettingKey);
        var normalisedBaseUrl = normalisedBaseUrlResult.Value;
        var hasChanges = false;
        if (normalisedBaseUrl is null)
        {
            if (existingSetting is not null)
            {
                appSettingRepository.Remove(existingSetting);
                hasChanges = true;
            }
        }
        else
        {
            if (existingSetting is null)
            {
                appSettingRepository.Add(new EntityAppSetting
                {
                    Key = McpPublicBaseUrlKey,
                    Value = normalisedBaseUrl
                });
                hasChanges = true;
            }
            else if (!string.Equals(existingSetting.Value, normalisedBaseUrl, StringComparison.Ordinal))
            {
                existingSetting.Value = normalisedBaseUrl;
                hasChanges = true;
            }
        }

        var diagnosticsValue = request.OAuthLifecycleDiagnosticsEnabled
            ? "true"
            : "false";
        if (existingOAuthDiagnosticsSetting is null)
        {
            appSettingRepository.Add(new EntityAppSetting
            {
                Key = OAuthTokenAuditCaptureState.SettingKey,
                Value = diagnosticsValue
            });
            hasChanges = true;
        }
        else if (!string.Equals(
            existingOAuthDiagnosticsSetting.Value,
            diagnosticsValue,
            StringComparison.OrdinalIgnoreCase))
        {
            existingOAuthDiagnosticsSetting.Value = diagnosticsValue;
            hasChanges = true;
        }

        hasChanges |= await timeZones.ApplyValidatedChangeAsync(request.SystemTimeZoneId);

        if (hasChanges)
        {
            await scope.SaveChangesAsync();
        }

        oauthTokenAuditCaptureState.SetEnabled(request.OAuthLifecycleDiagnosticsEnabled);
        return CreateConfigurationDto(normalisedBaseUrl, request.SystemTimeZoneId.Trim());
    }

    public async Task<string?> GetMcpPublicBaseUrlAsync()
    {
        using var scope = scopeFactory.CreateReadOnly();
        return await ReadMcpPublicBaseUrlAsync();
    }

    private async Task<string?> ReadMcpPublicBaseUrlAsync()
    {
        var setting = await appSettingRepository.GetByKeyAsync(McpPublicBaseUrlKey);
        var value = setting?.Value?.Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return null;
        }

        // Older installations could save credentials in this public URL.
        if (uri.UserInfo.Length > 0)
        {
            return new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty }.Uri.AbsoluteUri.TrimEnd('/');
        }

        return value;
    }

    private ConfigurationDto CreateConfigurationDto(string? mcpPublicBaseUrl, string systemTimeZoneId) =>
        new(
            jwtOptions.AllowInsecureCookies,
            mcpPublicBaseUrl,
            oauthTokenAuditCaptureState.IsEnabled,
            OAuthTokenAuditRetention.RetentionDays,
            systemTimeZoneId);

    private static (bool Success, string? Value, ApiError? Error) NormaliseMcpPublicBaseUrl(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return (true, null, null);
        }

        var trimmed = rawValue.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return (false, null, ApiErrors.BadRequest("mcpPublicBaseUrl must be an absolute URL."));
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            return (false, null, ApiErrors.BadRequest("mcpPublicBaseUrl must use http or https."));
        }

        if (uri.UserInfo.Length > 0)
        {
            return (false, null, ApiErrors.BadRequest("mcpPublicBaseUrl cannot include a username or password."));
        }

        if (!string.IsNullOrWhiteSpace(uri.Query) || !string.IsNullOrWhiteSpace(uri.Fragment))
        {
            return (false, null, ApiErrors.BadRequest("mcpPublicBaseUrl cannot include query string or fragment."));
        }

        var normalised = trimmed.TrimEnd('/');
        return string.IsNullOrWhiteSpace(normalised)
            ? (false, null, ApiErrors.BadRequest("mcpPublicBaseUrl is invalid."))
            : (true, normalised, null);
    }
}
