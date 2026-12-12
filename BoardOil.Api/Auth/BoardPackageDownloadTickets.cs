using System.Security.Cryptography;
using System.Text.Json;
using BoardOil.Abstractions.Attachment;
using BoardOil.Abstractions.Board;
using BoardOil.Contracts.Auth;
using BoardOil.Contracts.Common;
using Microsoft.AspNetCore.DataProtection;

namespace BoardOil.Api.Auth;

public sealed class BoardPackageDownloadTickets(
    IDataProtectionProvider protectionProvider,
    IAttachmentTransferCredentialValidator credentials,
    IBoardExportService exporter,
    TimeProvider clock)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private readonly IDataProtector protector = protectionProvider.CreateProtector("BoardOil.BoardPackageDownload.v1");

    public async Task<ApiResult<IssuedBoardPackageDownload>> IssueAsync(int boardId, int actorUserId,
        AttachmentTransferCredential credential, CancellationToken cancellationToken)
    {
        var validity = await credentials.ValidateAsync(actorUserId, credential, MachinePatScopes.McpRead, cancellationToken);
        if (!validity.Success)
        {
            return ApiErrors.Unauthorized("The originating credential is no longer valid.");
        }

        if (await exporter.CheckExportAccessAsync(boardId, actorUserId) is { } accessError)
        {
            return accessError;
        }

        var expiresAtUtc = clock.GetUtcNow().UtcDateTime.Add(Lifetime);
        if (validity.Data is { } credentialExpiry && credentialExpiry < expiresAtUtc)
        {
            expiresAtUtc = credentialExpiry;
        }

        var ticket = new DownloadTicket(boardId, actorUserId, credential, expiresAtUtc);
        var secret = protector.Protect(JsonSerializer.Serialize(ticket));
        return new IssuedBoardPackageDownload(secret, expiresAtUtc);
    }

    public async Task<ApiResult<BoardPackageDownloadAccess>> ValidateAsync(string secret, CancellationToken cancellationToken)
    {
        DownloadTicket? ticket;
        try
        {
            ticket = JsonSerializer.Deserialize<DownloadTicket>(protector.Unprotect(secret));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or JsonException)
        {
            return ApiErrors.Unauthorized("The board package download ticket is invalid.");
        }

        if (ticket is null || ticket.ExpiresAtUtc <= clock.GetUtcNow().UtcDateTime)
        {
            return ApiErrors.Unauthorized("The board package download ticket is invalid or expired.");
        }

        var validity = await credentials.ValidateAsync(ticket.ActorUserId, ticket.Credential, MachinePatScopes.McpRead, cancellationToken);
        if (!validity.Success)
        {
            return ApiErrors.Unauthorized("The originating credential is no longer valid.");
        }

        return new BoardPackageDownloadAccess(ticket.BoardId, ticket.ActorUserId);
    }

    private sealed record DownloadTicket(int BoardId, int ActorUserId, AttachmentTransferCredential Credential, DateTime ExpiresAtUtc);
}

public sealed record IssuedBoardPackageDownload(string Secret, DateTime ExpiresAtUtc);
public sealed record BoardPackageDownloadAccess(int BoardId, int ActorUserId);
