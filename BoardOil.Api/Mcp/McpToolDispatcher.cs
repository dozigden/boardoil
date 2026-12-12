using System.Text.Json;
using BoardOil.Api.Auth;
using BoardOil.Api.Configuration;
using BoardOil.Api.OAuth;
using BoardOil.Contracts.Auth;
using BoardOil.Mcp.Contracts;
using BoardOil.Mcp.Contracts.Schemas;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace BoardOil.Api.Mcp;

public sealed class McpToolDispatcher(
    McpServiceProviderAccessor serviceProviderAccessor,
    IHttpContextAccessor httpContextAccessor,
    McpToolRegistry toolRegistry,
    IMcpAuthorisationService authorisationService,
    BoardOilMcpOptions mcpOptions)
{
    private readonly McpServiceProviderAccessor _serviceProviderAccessor = serviceProviderAccessor;
    private readonly IHttpContextAccessor _httpContextAccessor = httpContextAccessor;
    private readonly McpToolRegistry _toolRegistry = toolRegistry;
    private readonly IMcpAuthorisationService _authorisationService = authorisationService;
    private readonly BoardOilMcpOptions _mcpOptions = mcpOptions;

    public async ValueTask<ListToolsResult> ListToolsAsync(RequestContext<ListToolsRequestParams> _, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var httpContext = _httpContextAccessor.HttpContext;
        var accessContext = _authorisationService.GetAccessContext(httpContext?.User);
        using var scope = _serviceProviderAccessor.ServiceProvider.CreateScope();
        var diagnosticsError = await scope.ServiceProvider.GetRequiredService<McpDiagnosticsAccess>()
            .EnsureAccessAsync(accessContext);
        var catalogueUrl = ToolSchemas.StylePresetCataloguePath;
        if (httpContext is not null)
        {
            var urls = scope.ServiceProvider.GetRequiredService<OAuthEndpointUrlResolver>();
            var publicUrl = await urls.ResolveAsync(httpContext.Request, ToolSchemas.StylePresetCataloguePath);
            catalogueUrl = new Uri(publicUrl, UriKind.Absolute).AbsoluteUri;
        }

        var encodedCatalogueUrl = JsonEncodedText.Encode(catalogueUrl).ToString();
        JsonElement ParseSchema(string schema) => McpToolCallHelpers.ParseJson(
            schema.Replace(ToolSchemas.StylePresetCatalogueUrlPlaceholder, encodedCatalogueUrl, StringComparison.Ordinal));

        var cardPreviewMetadata = await scope.ServiceProvider.GetRequiredService<McpCardPreview>()
            .GetToolMetadataAsync(accessContext?.ActorUserId);
        var tools = _toolRegistry.Definitions
            .Where(definition => !definition.RequiresDiagnostics || diagnosticsError is null)
            .Where(definition => _mcpOptions.AuthMode is not McpAuthMode.None || definition.Name != ToolNames.BoardExport)
            .Where(definition =>
                _mcpOptions.AuthMode is McpAuthMode.None
                || McpScopeRules.Allows(accessContext?.Scopes, definition.RequiredScope))
            .Select(definition => new Tool
            {
                Name = definition.Name,
                Description = definition.Description,
                InputSchema = ParseSchema(definition.InputSchemaJson),
                OutputSchema = ParseSchema(definition.OutputSchemaJson),
                Meta = definition.Name == ToolNames.CardGet ? cardPreviewMetadata : null,
                Annotations = new ToolAnnotations
                {
                    ReadOnlyHint = definition.Behaviour.ReadOnly,
                    DestructiveHint = definition.Behaviour.Destructive,
                    IdempotentHint = definition.Behaviour.Idempotent
                }
            })
            .ToList();

        return new ListToolsResult
        {
            Tools = tools
        };
    }

    public async ValueTask<CallToolResult> CallToolAsync(RequestContext<CallToolRequestParams> requestContext, CancellationToken cancellationToken)
    {
        var request = requestContext.Params;
        if (request is null || string.IsNullOrWhiteSpace(request.Name))
        {
            return McpToolCallHelpers.CreateErrorCallToolResult("validation_failed", "Tool name is required.", 400);
        }

        using var scope = _serviceProviderAccessor.ServiceProvider.CreateScope();
        var services = scope.ServiceProvider;
        var httpContext = _httpContextAccessor.HttpContext;
        var accessContext = _authorisationService.GetAccessContext(httpContext?.User);
        var actorUserId = accessContext?.ActorUserId ?? default;
        if (accessContext is null
            && httpContext?.User.TryGetUserId(out actorUserId) != true
            && !TryGetAnonymousActorUserId(httpContext, out actorUserId))
        {
            return McpToolCallHelpers.CreateErrorCallToolResult("unauthorized", "Invalid identity context.", 401);
        }

        var correlationId = httpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
        var invocationContext = new McpInvocationContext(services, actorUserId, accessContext, correlationId);

        if (!_toolRegistry.TryGetRegistration(request.Name, out var registration))
        {
            return McpToolCallHelpers.CreateErrorCallToolResult("tool_not_found", $"Unknown tool '{request.Name}'.", 404);
        }

        if (services.GetRequiredService(registration!.ImplementationType) is not IMcpTool tool)
        {
            return McpToolCallHelpers.CreateErrorCallToolResult("service_error", $"Tool '{request.Name}' is not executable.", 500);
        }

        var result = await tool.ExecuteAsync(invocationContext, request.Arguments, cancellationToken);
        if (request.Name == ToolNames.CardGet)
        {
            await services.GetRequiredService<McpCardPreview>()
                .AddResultMetadataAsync(result, actorUserId, request.Arguments);
        }

        return result;
    }

    private bool TryGetAnonymousActorUserId(HttpContext? httpContext, out int actorUserId)
    {
        actorUserId = default;
        if (_mcpOptions.AuthMode is not McpAuthMode.None)
        {
            return false;
        }

        if (httpContext is null)
        {
            return false;
        }

        var path = httpContext.Request.Path;
        var isMcpPath = path.StartsWithSegments("/mcp", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/v1/mcp", StringComparison.OrdinalIgnoreCase);
        if (!isMcpPath)
        {
            return false;
        }

        actorUserId = _mcpOptions.AnonymousActorUserId;
        return actorUserId > 0;
    }
}
