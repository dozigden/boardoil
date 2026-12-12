using BoardOil.Abstractions.Board;
using BoardOil.Api.Auth;
using BoardOil.Api.Configuration;
using BoardOil.Api.Endpoints;
using BoardOil.Api.OAuth;
using BoardOil.Contracts.Auth;
using BoardOil.Contracts.Board;
using BoardOil.Contracts.Common;
using BoardOil.Mcp.Contracts;
using BoardOil.Mcp.Contracts.Schemas;
using BoardOil.Services.Board.Import;

namespace BoardOil.Api.Mcp;

public sealed class BoardCreateTool(
    IBoardService boardService,
    IBoardCloneService boardCloneService,
    BoardPackageUploadTickets uploadTickets,
    IHttpContextAccessor httpContextAccessor,
    OAuthEndpointUrlResolver urls,
    JwtAuthOptions options,
    BoardOilMcpOptions mcpOptions,
    IMcpAuthorisationService authorisationService) : McpToolBase<BoardCreateInput, object>(authorisationService)
{
    private const string CreateDescription =
        "Create a board normally, or use clone mode to copy an accessible board's configuration without cards, archives or members. The actor owns the new board. Description is optional: cloning inherits it when omitted and an empty string clears it.";

    private const string ImportDescription =
        " Use import mode to request a one-attempt HTTPS PUT ticket. Upload the raw ZIP using the returned URL and headers. The upload returns the created board ID or an error.";

    public override McpToolDefinition Definition { get; } = new(
        ToolNames.BoardCreate,
        mcpOptions.AuthMode is McpAuthMode.None ? CreateDescription : CreateDescription + ImportDescription,
        mcpOptions.AuthMode is McpAuthMode.None ? ToolSchemas.BoardCreateInput : ToolSchemas.BoardCreateWithImportInput,
        mcpOptions.AuthMode is McpAuthMode.None ? ToolSchemas.BoardCreateOutput : ToolSchemas.BoardCreateWithImportOutput,
        MachinePatScopes.McpWrite,
        ToolDiscoveryOrder.BoardCreate,
        McpToolBehaviours.NonDestructive);

    protected override async Task<McpToolResult<object>> ExecuteCoreAsync(
        McpInvocationContext context,
        BoardCreateInput input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (input.Mode == "import")
        {
            return await IssueImportTicketAsync(context, input, cancellationToken);
        }

        var validationErrors = new List<ValidationError>();
        if (input.Mode is not ("normal" or "clone"))
        {
            validationErrors.Add(new ValidationError("mode", "Mode must be normal, clone or import."));
        }
        if (input.ByteLengthSpecified)
        {
            validationErrors.Add(new ValidationError("byteLength", "Byte length is only supported in import mode."));
        }
        if (input.Name is null)
        {
            validationErrors.Add(new ValidationError("name", "Board name is required."));
        }
        if (input.DescriptionSpecified && input.Description is null)
        {
            validationErrors.Add(new ValidationError("description", "Description must be a string when provided. Omit it to use the default or inherited description."));
        }
        if (input.Mode == "clone")
        {
            validationErrors.AddRange(McpToolCallHelpers.ValidateRequiredIdentifier(input.SourceBoardId, "sourceBoardId"));
        }
        else if (input.Mode == "normal" && input.SourceBoardIdSpecified)
        {
            validationErrors.Add(new ValidationError("sourceBoardId", "Source board ID must be omitted in normal mode."));
        }
        if (validationErrors.Count > 0)
        {
            return Failure(validationErrors);
        }

        McpToolError? accessError;
        if (input.Mode == "clone")
        {
            accessError = AuthorisationService.EnsureToolAccess(context.AccessContext, Definition.RequiredScope, input.SourceBoardId!.Value);
        }
        else
        {
            accessError = AuthorisationService.EnsureScopeAccess(context.AccessContext, Definition.RequiredScope);
        }
        if (accessError is not null)
        {
            return Failure(accessError);
        }

        ApiResult<BoardDto> result;
        if (input.Mode == "clone")
        {
            result = await boardCloneService.CloneBoardAsync(input.SourceBoardId!.Value,
                new CloneBoardRequest(input.Name!, input.Description), context.ActorUserId);
        }
        else
        {
            result = await boardService.CreateBoardAsync(new CreateBoardRequest(input.Name!, input.Description), context.ActorUserId);
        }
        if (!result.Success || result.Data is null)
        {
            return Failure(result.ToMcpError());
        }

        return Success(new BoardMutationReceipt(result.Data.Id, "created"));
    }

    private async Task<McpToolResult<object>> IssueImportTicketAsync(McpInvocationContext context, BoardCreateInput input,
        CancellationToken cancellationToken)
    {
        var validationErrors = new List<ValidationError>();
        if (input.ByteLength is null or <= 0)
        {
            validationErrors.Add(new("byteLength", "Enter the positive byte length of the board package ZIP."));
        }
        if (input.SourceBoardIdSpecified)
        {
            validationErrors.Add(new("sourceBoardId", "Source board ID is only supported in clone mode."));
        }
        if (input.DescriptionSpecified)
        {
            validationErrors.Add(new("description", "Import uses the description from the board package."));
        }
        var name = input.Name?.Trim();
        if (name is { Length: > BoardPackageImportLimits.MaxBoardNameLength })
        {
            validationErrors.Add(new("name", $"Board name must be {BoardPackageImportLimits.MaxBoardNameLength} characters or fewer."));
        }
        if (validationErrors.Count > 0) { return Failure(validationErrors); }

        if (mcpOptions.AuthMode == McpAuthMode.None || context.AccessContext?.Credential is not { } credential)
        {
            return Failure(new McpToolError("unauthorised", "Upload tickets require authenticated MCP.", 401));
        }
        var scopeError = AuthorisationService.EnsureScopeAccess(context.AccessContext, Definition.RequiredScope);
        if (scopeError is not null) { return Failure(scopeError); }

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

        var byteLength = input.ByteLength!.Value;
        var result = await uploadTickets.IssueAsync(context.ActorUserId, credential, byteLength, name, cancellationToken);
        if (!result.Success || result.Data is null) { return Failure(result.ToMcpError()); }

        return Success(new BoardImportUploadOutput(baseUrl + BoardPackageTransferEndpoints.UploadPath, "PUT",
            new Dictionary<string, string>
            {
                ["Authorization"] = $"{BoardPackageTransferEndpoints.AuthorisationScheme} {result.Data.Secret}",
                ["Content-Type"] = BoardPackageUploadTickets.ContentType
            }, byteLength, result.Data.ExpiresAtUtc));
    }
}
