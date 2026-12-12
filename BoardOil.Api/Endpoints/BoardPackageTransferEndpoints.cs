using System.Net.Http.Headers;
using BoardOil.Abstractions.Board;
using BoardOil.Contracts.Board;
using BoardOil.Api.Auth;
using BoardOil.Api.Configuration;
using BoardOil.Api.Extensions;
using BoardOil.Contracts.Common;
using BoardOil.Mcp.Contracts;
using Microsoft.AspNetCore.Http.Features;

namespace BoardOil.Api.Endpoints;

public static class BoardPackageTransferEndpoints
{
    public const string AuthorisationScheme = "BoardOilBoardPackage";
    public const string DownloadPath = "/api/board-package-transfers/download";
    public const string UploadPath = "/api/board-package-transfers/upload";

    public static void MapBoardPackageTransferEndpoints(this IEndpointRouteBuilder app)
    {
        // The endpoint authenticates the transfer ticket independently of the API identity.
        app.MapGet(DownloadPath, DownloadAsync).AllowAnonymous().WithTags("Boards");
        app.MapPut(UploadPath, UploadAsync).AllowAnonymous().WithTags("Boards");
    }

    private static async Task<IResult> DownloadAsync(HttpContext context, JwtAuthOptions options,
        BoardPackageDownloadTickets tickets, IBoardExportService exporter, BoardOilBuildInfo buildInfo)
    {
        var (secret, error) = ReadTicket(context, options, "download");
        if (error is not null) { return error.ToHttpResult(); }

        var access = await tickets.ValidateAsync(secret!, context.RequestAborted);
        if (!access.Success)
        {
            context.Response.Headers.WWWAuthenticate = AuthorisationScheme;
            return access.ToHttpResult();
        }

        var result = await exporter.ExportBoardAsync(access.Data!.BoardId, access.Data.ActorUserId,
            buildInfo.Version, context.RequestAborted);
        if (!result.Success)
        {
            return result.ToHttpResult();
        }

        var export = result.Data!;
        return Results.File(export.Content, export.ContentType, export.FileName);
    }

    private static async Task<IResult> UploadAsync(HttpContext context, JwtAuthOptions options,
        BoardPackageUploadTickets tickets, IBoardPackageImportService importer)
    {
        var (secret, error) = ReadTicket(context, options, "upload");
        if (error is not null) { return error.ToHttpResult(); }

        var request = context.Request;
        var bodyLimit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        var access = await tickets.ClaimAsync(secret!, request.ContentLength, request.ContentType,
            bodyLimit?.MaxRequestBodySize, context.RequestAborted);
        if (!access.Success)
        {
            if (access.StatusCode == StatusCodes.Status401Unauthorized) { context.Response.Headers.WWWAuthenticate = AuthorisationScheme; }
            return access.ToHttpResult();
        }

        var ticket = access.Data!;
        if (bodyLimit is { IsReadOnly: false })
        {
            bodyLimit.MaxRequestBodySize = ticket.ByteLength;
        }
        var import = new ImportBoardPackageRequest(ticket.Name, request.Body) { DeclaredByteLength = ticket.ByteLength };
        var result = await importer.ImportBoardPackageAsync(import, ticket.ActorUserId, context.RequestAborted,
            cancellationToken => tickets.CheckCredentialAsync(ticket, cancellationToken));
        if (!result.Success)
        {
            if (result.StatusCode == StatusCodes.Status401Unauthorized) { context.Response.Headers.WWWAuthenticate = AuthorisationScheme; }
            return result.ToHttpResult();
        }

        return Results.Json(new BoardMutationReceipt(result.Data!.Id, "created"), statusCode: StatusCodes.Status201Created);
    }

    private static (string? Secret, ApiError? Error) ReadTicket(HttpContext context, JwtAuthOptions options, string operation)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.Pragma = "no-cache";

        if (!context.Request.IsHttps && !options.AllowInsecureCookies)
        {
            return (null, ApiErrors.BadRequest("Board package transfers require HTTPS."));
        }

        var values = context.Request.Headers.Authorization;
        if (values.Count != 1 || !AuthenticationHeaderValue.TryParse(values[0], out var header)
            || !string.Equals(header.Scheme, AuthorisationScheme, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(header.Parameter))
        {
            context.Response.Headers.WWWAuthenticate = AuthorisationScheme;
            return (null, ApiErrors.Unauthorized($"A board package {operation} ticket is required."));
        }

        return (header.Parameter, null);
    }
}
