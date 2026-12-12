using BoardOil.Api.Auth;
using BoardOil.Api.Configuration;
using BoardOil.Api.Endpoints;
using BoardOil.Api.OAuth;
using BoardOil.Contracts.Auth;
using BoardOil.Mcp.Contracts;
using BoardOil.Mcp.Contracts.Schemas;

namespace BoardOil.Api.Mcp;

public sealed class BoardExportTool(BoardPackageDownloadTickets tickets, IHttpContextAccessor httpContextAccessor,
    OAuthEndpointUrlResolver urls, JwtAuthOptions options, BoardOilMcpOptions mcpOptions, IMcpAuthorisationService authorisationService)
    : McpToolBase<BoardExportInput, BoardExportOutput>(authorisationService)
{
    public override McpToolDefinition Definition { get; } = new(ToolNames.BoardExport,
        "Issue a short-lived HTTPS GET ticket for a board package ZIP. Requires authenticated MCP and permission to manage the board's settings. Use the returned URL and Authorization header to save the ZIP with an HTTP client. Keep the header secret and out of URLs and logs.",
        ToolSchemas.BoardExportInput, ToolSchemas.BoardExportOutput, MachinePatScopes.McpRead,
        ToolDiscoveryOrder.BoardExport, McpToolBehaviours.ReadOnly);

    protected override async Task<McpToolResult<BoardExportOutput>> ExecuteCoreAsync(
        McpInvocationContext context, BoardExportInput input, CancellationToken cancellationToken)
    {
        var errors = McpToolCallHelpers.ValidateRequiredIdentifier(input.BoardId, "boardId");
        if (errors.Count > 0) { return Failure(errors); }

        if (mcpOptions.AuthMode == McpAuthMode.None || context.AccessContext?.Credential is not { } credential)
        {
            return Failure(new McpToolError("unauthorised", "Download tickets require authenticated MCP.", 401));
        }

        var boardId = input.BoardId!.Value;
        var accessError = AuthorisationService.EnsureToolAccess(context.AccessContext, Definition.RequiredScope, boardId);
        if (accessError is not null) { return Failure(accessError); }

        var http = httpContextAccessor.HttpContext;
        if (http is null || (!http.Request.IsHttps && !options.AllowInsecureCookies))
        {
            return Failure(new McpToolError("invalid_request", "Board package transfers require HTTPS.", 400));
        }

        var baseUrl = await urls.GetPublicBaseUrlAsync(http.Request);
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && !(options.AllowInsecureCookies && uri.Scheme == Uri.UriSchemeHttp)))
        {
            return Failure(new McpToolError("invalid_request", "The public board package transfer URL must use HTTPS.", 400));
        }

        var result = await tickets.IssueAsync(boardId, context.ActorUserId, credential, cancellationToken);
        if (!result.Success || result.Data is null) { return Failure(result.ToMcpError()); }

        return Success(new(baseUrl + BoardPackageTransferEndpoints.DownloadPath, "GET",
            new Dictionary<string, string>
            {
                ["Authorization"] = $"{BoardPackageTransferEndpoints.AuthorisationScheme} {result.Data.Secret}"
            }, result.Data.ExpiresAtUtc));
    }
}
