using System.Text.Json;
using System.Text.Json.Nodes;
using BoardOil.Abstractions.CardType;
using BoardOil.Abstractions.Users;
using BoardOil.Api.Configuration;
using BoardOil.Api.OAuth;
using BoardOil.Contracts.Auth;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.FileProviders.Physical;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace BoardOil.Api.Mcp;

internal sealed class McpCardPreview(
    IWebHostEnvironment environment,
    IHttpContextAccessor httpContextAccessor,
    IMcpAuthorisationService authorisationService,
    BoardOilMcpOptions options,
    IUserService userService,
    ICardTypeService cardTypeService,
    OAuthEndpointUrlResolver urls,
    ILogger<McpCardPreview> logger)
{
    private const string FileName = "mcp-card-preview.html";
    private const string ResourcePath = "ui://boardoil/card-preview.html";
    private const string ResourceUri = ResourcePath + "?v=1";
    private const string MimeType = "text/html;profile=mcp-app";
    private const string PreviewKey = "io.boardoil/cardPreview";

    public JsonObject? GetToolMetadata(int? actorUserId)
    {
        if (!IsAvailableFor(actorUserId))
        {
            return null;
        }

        return new JsonObject { ["ui"] = new JsonObject { ["resourceUri"] = ResourceUri } };
    }

    public ListResourcesResult ListResources() => new()
    {
        Resources = CanReadResource() && FindFile() is not null
            ? [new Resource { Uri = ResourceUri, Name = "BoardOil card preview", MimeType = MimeType }]
            : []
    };

    public async ValueTask<ReadResourceResult> ReadResourceAsync(string? uri, CancellationToken cancellationToken)
    {
        if (uri is null || uri.Split('?', 2)[0] != ResourcePath || !CanReadResource() || FindFile() is not { } file)
        {
            throw new McpProtocolException("Unknown resource.", McpErrorCode.ResourceNotFound);
        }

        await using var stream = file.CreateReadStream();
        using var reader = new StreamReader(stream);
        return new ReadResourceResult
        {
            Contents =
            [
                new TextResourceContents
                {
                    Uri = uri,
                    MimeType = MimeType,
                    Text = await reader.ReadToEndAsync(cancellationToken),
                    Meta = new JsonObject
                    {
                        ["ui"] = new JsonObject { ["prefersBorder"] = false },
                        // Let Codex use the reported height even when the card is shorter than its default minimum.
                        ["openai/widgetMinFrameHeight"] = 0
                    }
                }
            ]
        };
    }

    public async Task AddResultMetadataAsync(
        CallToolResult result, int actorUserId, IDictionary<string, JsonElement>? arguments)
    {
        if (result.IsError is true || result.StructuredContent is not { } card || FindFile() is null)
        {
            return;
        }

        JsonObject? preview = null;
        try
        {
            preview = await CreateResultMetadataAsync(actorUserId, arguments, card);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not prepare the MCP card preview.");
        }

        result.Meta ??= new JsonObject();
        result.Meta[PreviewKey] = preview ?? new JsonObject { ["enabled"] = false };
        if (preview is not null)
        {
            // Codex can replace an earlier preview with a later result that reuses its widget session.
            result.Meta["openai/widgetSessionId"] = Guid.NewGuid().ToString("N");
        }
    }

    private async Task<JsonObject?> CreateResultMetadataAsync(
        int actorUserId, IDictionary<string, JsonElement>? arguments, JsonElement card)
    {
        var request = httpContextAccessor.HttpContext?.Request;
        if (request is null || arguments is null || !arguments.TryGetValue("boardId", out var board)
            || !userService.AreMcpCardPreviewsEnabled(actorUserId))
        {
            return null;
        }

        var boardId = board.GetInt32();
        var cardId = card.GetProperty("id").GetInt32();
        var cardTypeId = card.GetProperty("cardTypeId").GetInt32();
        var cardRoute = card.TryGetProperty("archivedAtUtc", out _) ? "archived" : "card";
        var cardUrl = await urls.ResolveAsync(request, $"/boards/{boardId}/{cardRoute}/{cardId}");
        var cardTypes = await cardTypeService.GetCardTypesAsync(boardId, actorUserId);
        var cardType = cardTypes.Data?.FirstOrDefault(type => type.Id == cardTypeId);

        var metadata = new JsonObject { ["cardUrl"] = cardUrl };
        if (cardType is not null)
        {
            metadata["cardTypeStyle"] = new JsonObject
            {
                ["styleName"] = cardType.StyleName,
                ["stylePropertiesJson"] = cardType.StylePropertiesJson
            };
        }

        return metadata;
    }

    private bool CanReadResource()
    {
        var access = authorisationService.GetAccessContext(httpContextAccessor.HttpContext?.User);
        if (options.AuthMode is not McpAuthMode.None && !McpScopeRules.Allows(access?.Scopes, MachinePatScopes.McpRead))
        {
            return false;
        }

        return IsEnabledFor(access?.ActorUserId);
    }

    private bool IsAvailableFor(int? actorUserId) => FindFile() is not null && IsEnabledFor(actorUserId);

    private bool IsEnabledFor(int? actorUserId)
    {
        var userId = actorUserId ?? (options.AuthMode is McpAuthMode.None ? options.AnonymousActorUserId : 0);
        return userId > 0 && userService.AreMcpCardPreviewsEnabled(userId);
    }

    private IFileInfo? FindFile()
    {
        var packagedFile = environment.WebRootFileProvider.GetFileInfo(FileName);
        if (packagedFile.Exists)
        {
            return packagedFile;
        }

        if (environment.IsDevelopment())
        {
            var developmentFile = new FileInfo(Path.Combine(environment.ContentRootPath, "..", "BoardOil.Web", "dist", FileName));
            if (developmentFile.Exists)
            {
                return new PhysicalFileInfo(developmentFile);
            }
        }

        return null;
    }
}
