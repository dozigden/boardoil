using System.Security.Cryptography;
using System.Text;
using BoardOil.Abstractions.Attachment;
using BoardOil.Contracts.Auth;
using BoardOil.Contracts.Common;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;

namespace BoardOil.Api.Auth;

public sealed class BoardPackageUploadTickets(
    BoardPackageUploadTicketStore store,
    IAttachmentTransferCredentialValidator credentials,
    TimeProvider clock)
{
    public const string ContentType = "application/zip";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    public async Task<ApiResult<IssuedBoardPackageUpload>> IssueAsync(int actorUserId,
        AttachmentTransferCredential credential, long byteLength, string? name, CancellationToken cancellationToken)
    {
        var validity = await credentials.ValidateAsync(actorUserId, credential, MachinePatScopes.McpWrite, cancellationToken);
        if (!validity.Success) { return InvalidCredential(); }

        var now = clock.GetUtcNow().UtcDateTime;
        var expires = now.Add(Lifetime);
        if (validity.Data is { } credentialExpiry && credentialExpiry < expires)
        {
            expires = credentialExpiry;
        }
        if (expires <= now) { return InvalidCredential(); }

        var secret = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        store.Add(HashSecret(secret), new(actorUserId, credential, byteLength, name, expires), expires - now);
        return new IssuedBoardPackageUpload(secret, expires);
    }

    public async Task<ApiResult<BoardPackageUploadAccess>> ClaimAsync(string secret, long? contentLength,
        string? contentType, long? maxRequestBodySize, CancellationToken cancellationToken)
    {
        if (secret.Length != 43) { return InvalidTicket(); }
        var key = HashSecret(secret);
        var ticket = store.Get(key);
        if (ticket is null || ticket.ExpiresAtUtc <= clock.GetUtcNow().UtcDateTime) { return InvalidTicket(); }

        if (await CheckCredentialAsync(ticket, cancellationToken) is { } accessError) { return accessError; }
        if (contentLength != ticket.ByteLength || !string.Equals(contentType, ContentType, StringComparison.OrdinalIgnoreCase))
        {
            return ApiErrors.ValidationFailed([new("content", "Content-Length and Content-Type must match the upload ticket.")]);
        }
        if (maxRequestBodySize is { } maxSize && ticket.ByteLength > maxSize)
        {
            return new ApiError(StatusCodes.Status413PayloadTooLarge, $"The board package exceeds the host request body limit of {maxSize} bytes.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (ticket.ExpiresAtUtc <= clock.GetUtcNow().UtcDateTime || !store.TryRemove(key)) { return InvalidTicket(); }
        return ticket;
    }

    public async Task<ApiError?> CheckCredentialAsync(BoardPackageUploadAccess ticket, CancellationToken cancellationToken)
    {
        var validity = await credentials.ValidateAsync(ticket.ActorUserId, ticket.Credential, MachinePatScopes.McpWrite, cancellationToken);
        return validity.Success ? null : InvalidCredential();
    }

    private static string HashSecret(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    private static ApiError InvalidTicket() => ApiErrors.Unauthorized("The board package upload ticket is invalid, expired or already used.");
    private static ApiError InvalidCredential() => ApiErrors.Unauthorized("The originating credential is no longer valid.");
}

public sealed class BoardPackageUploadTicketStore : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions());
    private readonly object claimLock = new();

    internal void Add(string key, BoardPackageUploadAccess ticket, TimeSpan lifetime) => cache.Set(key, ticket, lifetime);
    internal BoardPackageUploadAccess? Get(string key) => cache.Get<BoardPackageUploadAccess>(key);

    internal bool TryRemove(string key)
    {
        // Exactly one request may claim a live ticket before reading the request body.
        lock (claimLock)
        {
            if (!cache.TryGetValue(key, out _)) { return false; }
            cache.Remove(key);
            return true;
        }
    }

    public void Dispose() => cache.Dispose();
}

public sealed record IssuedBoardPackageUpload(string Secret, DateTime ExpiresAtUtc);
public sealed record BoardPackageUploadAccess(
    int ActorUserId, AttachmentTransferCredential Credential, long ByteLength, string? Name, DateTime ExpiresAtUtc);
