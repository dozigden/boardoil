using System.Net.Http.Headers;
using BoardOil.Abstractions.Board;
using BoardOil.Api.Auth;
using BoardOil.Api.Configuration;
using BoardOil.Api.Extensions;
using BoardOil.Contracts.Common;

namespace BoardOil.Api.Endpoints;

public static class BoardPackageTransferEndpoints
{
    public const string AuthorisationScheme = "BoardOilBoardPackage";
    public const string DownloadPath = "/api/board-package-transfers/download";

    public static void MapBoardPackageTransferEndpoints(this IEndpointRouteBuilder app)
    {
        // The endpoint authenticates the transfer ticket independently of the API identity.
        app.MapGet(DownloadPath, DownloadAsync).AllowAnonymous().WithTags("Boards");
    }

    private static async Task<IResult> DownloadAsync(HttpContext context, JwtAuthOptions options,
        BoardPackageDownloadTickets tickets, IBoardExportService exporter, BoardOilBuildInfo buildInfo)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.Pragma = "no-cache";

        if (!context.Request.IsHttps && !options.AllowInsecureCookies)
        {
            return ((ApiResult)ApiErrors.BadRequest("Board package transfers require HTTPS.")).ToHttpResult();
        }

        var values = context.Request.Headers.Authorization;
        if (values.Count != 1 || !AuthenticationHeaderValue.TryParse(values[0], out var header)
            || !string.Equals(header.Scheme, AuthorisationScheme, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(header.Parameter))
        {
            context.Response.Headers.WWWAuthenticate = AuthorisationScheme;
            return ((ApiResult)ApiErrors.Unauthorized("A board package download ticket is required.")).ToHttpResult();
        }

        var access = await tickets.ValidateAsync(header.Parameter, context.RequestAborted);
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
}
