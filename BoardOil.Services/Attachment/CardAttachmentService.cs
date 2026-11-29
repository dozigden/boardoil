using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using BoardOil.Abstractions;
using BoardOil.Abstractions.Attachment;
using BoardOil.Abstractions.Board;
using BoardOil.Abstractions.DataAccess;
using BoardOil.Contracts.Card;
using BoardOil.Contracts.Common;
using BoardOil.Data.Abstractions.Attachment;
using BoardOil.Data.Abstractions.Card;
using BoardOil.Data.Abstractions.Entities;
using BoardOil.Data.Abstractions.Image;
using BoardOil.Services.Card;
using Microsoft.EntityFrameworkCore;

namespace BoardOil.Services.Attachment;

public sealed class CardAttachmentService(
    IAttachmentRepository attachments, ICardRepository cards, IArchivedCardRepository archives,
    IBoardAuthorisationService authorisation, IAttachmentStorageService storage, AttachmentStorageOptions options,
    IDbContextScopeFactory scopes, IBoardEvents events, IImageRepository images, ILogger<CardAttachmentService>? logger = null) : ICardAttachmentService
{
    private static readonly SemaphoreSlim ThumbnailWriteLock = new(1, 1);

    public async Task<ApiResult<CardAttachmentListDto>> ListAsync(int boardId, int cardId, bool archived, int actorUserId)
    {
        using var scope = scopes.CreateReadOnly();
        if (!await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.BoardAccess))
        {
            return ApiErrors.Forbidden("You do not have access to this board.");
        }
        IQueryable<EntityCardAttachment> query;
        if (archived)
        {
            var card = await archives.GetByBoardCardIdAsync(boardId, cardId);
            if (card is null) { return ApiErrors.NotFound("Archived card not found."); }
            query = attachments.Query().Where(x => x.ArchivedCardId == card.Id);
        }
        else
        {
            var card = await cards.GetWithTagsAndBoardAsync(boardId, cardId);
            if (card is null) { return ApiErrors.NotFound("Card not found."); }
            query = attachments.Query().Where(x => x.CardId == card.Id);
        }
        var items = await query.Where(x => x.State == AttachmentState.Ready).OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Id).ToListAsync();
        return new CardAttachmentListDto(items.Select(ToDto).ToList(), options.MaxUploadByteLength);
    }

    public async Task<ApiResult<int>> CheckUploadAccessAsync(int boardId, int cardId, int actorUserId)
    {
        using var scope = scopes.CreateReadOnly();
        if (!await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.CardUpdate))
        {
            return ApiErrors.Forbidden("You do not have permission for this action.");
        }
        var card = await cards.GetWithTagsAndBoardAsync(boardId, cardId);
        if (card is null) { return ApiErrors.NotFound("Card not found."); }
        return ApiResults.Ok(card.Id);
    }

    // Participates in the caller's publication transaction and updates the owning card timestamp.
    public async Task<bool> PrepareUploadPublicationAsync(int boardId, int cardId, int expectedDatabaseCardId, int actorUserId)
    {
        if (!await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.CardUpdate)) { return false; }
        var card = await cards.GetWithTagsAndBoardAsync(boardId, cardId);
        if (card is null || card.Id != expectedDatabaseCardId) { return false; }
        card.CardUpdatedUtc = DateTime.UtcNow;
        return true;
    }

    public async Task<ApiResult<CardAttachmentDto>> UploadAsync(int boardId, int cardId, int actorUserId,
        string fileName, string? contentType, Stream content, CancellationToken cancellationToken = default)
        => await UploadAsync(boardId, cardId, actorUserId, fileName, contentType, content, null, null, cancellationToken);

    public async Task<ApiResult<CardAttachmentDto>> UploadAsync(int boardId, int cardId, int actorUserId,
        string fileName, string? contentType, Stream content, Stream? thumbnail, string? thumbnailContentType,
        CancellationToken cancellationToken = default)
    {
        var check = await CheckUploadAccessAsync(boardId, cardId, actorUserId);
        if (!check.Success) { return new ApiError(check.StatusCode, check.Message!); }
        PreparedAttachmentFile? prepared = null;
        var published = false;
        try
        {
            var name = AttachmentFileMetadata.FileName(fileName);
            prepared = await PrepareAsync(content, name, contentType, actorUserId, check.Data, cancellationToken: cancellationToken);
            if (thumbnail is not null && await IsSupportedImageAsync(prepared.StorageKey, cancellationToken))
            {
                await TryStoreUploadThumbnailAsync(prepared.Id, thumbnail, thumbnailContentType, cancellationToken);
            }
            // Once publication starts, finish it even if the client disconnects.
            cancellationToken.ThrowIfCancellationRequested();
            using var scope = scopes.Create();
            EntityCardAttachment? attachment = null;
            CardDto? updatedCard = null;
            await scope.Transaction(async (transactionScope, transaction) =>
            {
                if (!await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.CardUpdate))
                {
                    throw new AttachmentOwnerChangedException();
                }
                var card = await cards.GetWithTagsAndBoardAsync(boardId, cardId);
                if (card is null || card.Id != check.Data) { throw new AttachmentOwnerChangedException(); }
                attachment = Publish(prepared);
                attachment.Card = card;
                card.CardUpdatedUtc = DateTime.UtcNow;
                await transactionScope.SaveChangesAsync();
                updatedCard = await CardDtoEnrichment.EnrichAssignedUserImageAsync(card.ToCardDto(), images);
                await transaction.CommitAsync();
            });
            published = true;
            var dto = ToDto(attachment!);
            await events.CardUpdatedAsync(boardId, updatedCard!);
            await events.AttachmentAddedAsync(boardId, cardId, dto);
            return ApiResults.Created(dto);
        }
        catch (AttachmentNameConflictException exception) { return new ApiError(409, exception.Message); }
        catch (ArgumentException exception) { return ApiErrors.ValidationFailed([new("file", exception.Message)]); }
        catch (AttachmentSizeException exception) { return new ApiError(413, exception.Message); }
        catch (AttachmentOwnerChangedException) { return new ApiError(409, "The card or its permissions changed. Reload and retry."); }
        finally
        {
            if (prepared is not null && !published) { await AbandonAsync(prepared.Id); }
        }
    }

    public async Task<ApiResult<AttachmentDownload>> DownloadAsync(int boardId, int attachmentId, int actorUserId)
    {
        using var scope = scopes.CreateReadOnly();
        if (!await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.BoardAccess))
        {
            return ApiErrors.Forbidden("You do not have access to this board.");
        }
        var attachment = await attachments.Query().Where(x => x.Id == attachmentId && x.State == AttachmentState.Ready &&
            ((x.Card != null && x.Card.BoardId == boardId) || (x.ArchivedCard != null && x.ArchivedCard.BoardId == boardId)))
            .SingleOrDefaultAsync();
        if (attachment is null) { return ApiErrors.NotFound("Attachment not found."); }
        try { return new AttachmentDownload(attachment.OriginalFileName, storage.OpenRead(attachment.StorageKey)); }
        catch (FileNotFoundException) { return ApiErrors.NotFound("The attachment file is unavailable."); }
        catch (DirectoryNotFoundException) { return ApiErrors.NotFound("The attachment file is unavailable."); }
    }

    public async Task<ApiResult<AttachmentImageContent>> ViewImageAsync(int boardId, int cardId, bool archived,
        string fileName, int actorUserId, CancellationToken cancellationToken = default)
    {
        using var scope = scopes.CreateReadOnly();
        if (!await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.BoardAccess))
        {
            return ApiErrors.Forbidden("You do not have access to this board.");
        }

        string normalisedFileName;
        try { normalisedFileName = AttachmentFileMetadata.FileName(fileName).ToUpperInvariant(); }
        catch (ArgumentException) { return ApiErrors.NotFound("Attachment image not found."); }

        IQueryable<EntityCardAttachment> query;
        if (archived)
        {
            var card = await archives.GetByBoardCardIdAsync(boardId, cardId);
            if (card is null) { return ApiErrors.NotFound("Archived card not found."); }
            query = attachments.Query().Where(x => x.ArchivedCardId == card.Id);
        }
        else
        {
            var card = await cards.GetWithTagsAndBoardAsync(boardId, cardId);
            if (card is null) { return ApiErrors.NotFound("Card not found."); }
            query = attachments.Query().Where(x => x.CardId == card.Id);
        }

        var attachment = await query.SingleOrDefaultAsync(
            x => x.State == AttachmentState.Ready && x.NormalisedFileName == normalisedFileName, cancellationToken);
        if (attachment is null) { return ApiErrors.NotFound("Attachment image not found."); }

        Stream? content = null;
        try
        {
            content = storage.OpenRead(attachment.StorageKey);
            if (!content.CanSeek)
            {
                var buffered = new MemoryStream();
                await content.CopyToAsync(buffered, cancellationToken);
                await content.DisposeAsync();
                content = buffered;
            }

            var info = AttachmentImageInspector.InspectOriginal(content);
            content.Position = 0;
            return new AttachmentImageContent(content, info.ContentType, info.Width, info.Height);
        }
        catch (UnsupportedAttachmentImageException)
        {
            if (content is not null) { await content.DisposeAsync(); }
            return new ApiError(415, "Attachment is not a supported PNG, JPEG, WebP or GIF image.");
        }
        catch (AttachmentImageDimensionsException exception)
        {
            if (content is not null) { await content.DisposeAsync(); }
            return new ApiError(422, exception.Message);
        }
        catch (FileNotFoundException)
        {
            if (content is not null) { await content.DisposeAsync(); }
            return ApiErrors.NotFound("The attachment file is unavailable.");
        }
        catch (DirectoryNotFoundException)
        {
            if (content is not null) { await content.DisposeAsync(); }
            return ApiErrors.NotFound("The attachment file is unavailable.");
        }
        catch
        {
            if (content is not null) { await content.DisposeAsync(); }
            throw;
        }
    }

    public async Task<ApiResult<AttachmentThumbnailContent>> ViewThumbnailAsync(
        int boardId, int attachmentId, int actorUserId)
    {
        using var scope = scopes.CreateReadOnly();
        if (!await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.BoardAccess))
        {
            return ApiErrors.Forbidden("You do not have access to this board.");
        }
        var key = await attachments.Query()
            .Where(x => x.Id == attachmentId && x.State == AttachmentState.Ready &&
                ((x.Card != null && x.Card.BoardId == boardId) ||
                 (x.ArchivedCard != null && x.ArchivedCard.BoardId == boardId)))
            .Select(x => x.ThumbnailStorageKey)
            .SingleOrDefaultAsync();
        if (key is null) { return ApiErrors.NotFound("Attachment thumbnail not found."); }
        try { return new AttachmentThumbnailContent(storage.OpenRead(key)); }
        catch (FileNotFoundException) { return ApiErrors.NotFound("Attachment thumbnail not found."); }
        catch (DirectoryNotFoundException) { return ApiErrors.NotFound("Attachment thumbnail not found."); }
    }

    public async Task<ApiResult> PutThumbnailAsync(int boardId, int attachmentId, int actorUserId, string? contentType,
        Stream content, CancellationToken cancellationToken = default)
    {
        using (var accessScope = scopes.CreateReadOnly())
        {
            if (!await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.CardUpdate))
            {
                return ApiErrors.Forbidden("You do not have permission for this action.");
            }
        }

        byte[] bytes;
        try { bytes = await ReadThumbnailAsync(content, contentType, cancellationToken); }
        catch (AttachmentSizeException exception) { return new ApiError(413, exception.Message); }
        catch (UnsupportedAttachmentImageException)
        {
            return new ApiError(415, "Thumbnail must be a PNG image.");
        }
        catch (AttachmentImageDimensionsException exception) { return new ApiError(422, exception.Message); }

        await ThumbnailWriteLock.WaitAsync(cancellationToken);
        try
        {
            using var scope = scopes.Create();
            if (!await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.CardUpdate))
            {
                return ApiErrors.Forbidden("You do not have permission for this action.");
            }
            var attachment = await attachments.Query().SingleOrDefaultAsync(x => x.Id == attachmentId &&
                x.State == AttachmentState.Ready &&
                ((x.Card != null && x.Card.BoardId == boardId) ||
                 (x.ArchivedCard != null && x.ArchivedCard.BoardId == boardId)), cancellationToken);
            if (attachment is null) { return ApiErrors.NotFound("Attachment not found."); }
            if (!await IsSupportedImageAsync(attachment.StorageKey, cancellationToken))
            {
                return new ApiError(415, "Attachment is not a supported PNG, JPEG, WebP or GIF image.");
            }
            if (attachment.ThumbnailStorageKey is not null && ThumbnailFileExists(attachment.ThumbnailStorageKey))
            {
                return ApiResults.Ok();
            }

            var key = Guid.NewGuid().ToString("N");
            var published = false;
            try
            {
                await WriteThumbnailAsync(key, bytes, cancellationToken);
                attachment.ThumbnailStorageKey = key;
                await scope.SaveChangesAsync(cancellationToken);
                published = true;
            }
            finally
            {
                if (!published) { DeleteStagedThumbnail(key); }
            }
            return ApiResults.Ok();
        }
        finally { ThumbnailWriteLock.Release(); }
    }

    public async Task<ApiResult> DeleteAsync(int boardId, int cardId, int attachmentId, int actorUserId)
    {
        using var scope = scopes.CreateWithTransaction(System.Data.IsolationLevel.Serializable);
        if (!await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.CardUpdate))
        {
            return ApiErrors.Forbidden("You do not have permission for this action.");
        }
        var card = await cards.GetWithTagsAndBoardAsync(boardId, cardId);
        if (card is null) { return ApiErrors.NotFound("Card not found."); }
        var attachment = await attachments.Query().SingleOrDefaultAsync(x => x.Id == attachmentId && x.CardId == card.Id && x.State == AttachmentState.Ready);
        if (attachment is null) { return ApiErrors.NotFound("Attachment not found."); }
        return await DeleteAttachmentAsync(boardId, cardId, attachment, card, scope);
    }

    public async Task<ApiResult> DeleteFromBoardAsync(int boardId, int attachmentId, int actorUserId)
    {
        using var scope = scopes.CreateWithTransaction(System.Data.IsolationLevel.Serializable);
        if (!await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.BoardManageSettings))
        {
            return ApiErrors.Forbidden("Owner permission required to delete board attachments.");
        }
        var attachment = await attachments.Query().Include(x => x.Card).Include(x => x.ArchivedCard)
            .SingleOrDefaultAsync(x => x.Id == attachmentId && x.State == AttachmentState.Ready
                && ((x.Card != null && x.Card.BoardId == boardId)
                    || (x.ArchivedCard != null && x.ArchivedCard.BoardId == boardId)));
        if (attachment is null) { return ApiErrors.NotFound("Attachment not found."); }

        if (attachment.Card is not null)
        {
            var cardId = attachment.Card.BoardCardId;
            var card = await cards.GetWithTagsAndBoardAsync(boardId, cardId);
            return await DeleteAttachmentAsync(boardId, cardId, attachment, card, scope);
        }
        return await DeleteAttachmentAsync(boardId, attachment.ArchivedCard!.OriginalCardId, attachment, null, scope);
    }

    private async Task<ApiResult> DeleteAttachmentAsync(int boardId, int cardId, EntityCardAttachment attachment,
        EntityBoardCard? card, IDbContextScope scope)
    {
        MarkForDeletion(attachment);
        if (card is not null) { card.CardUpdatedUtc = DateTime.UtcNow; }
        await scope.SaveChangesAsync();
        await DeleteFilesAsync([attachment.StorageKey]);
        if (card is not null)
        {
            await events.CardUpdatedAsync(boardId, await CardDtoEnrichment.EnrichAssignedUserImageAsync(card.ToCardDto(), images));
        }
        await events.AttachmentDeletedAsync(boardId, cardId, attachment.Id);
        return ApiResults.Ok();
    }

    // These ownership/deletion methods participate in the caller's transaction; they do not save.
    public async Task ArchiveAsync(EntityBoardCard card, EntityArchivedCard archive)
    {
        foreach (var attachment in await attachments.Query().Where(x => x.CardId == card.Id).ToListAsync())
        {
            attachment.Card = null;
            attachment.CardId = null;
            attachment.ArchivedCard = archive;
        }
    }

    public async Task RestoreAsync(EntityArchivedCard archive, EntityBoardCard card)
    {
        foreach (var attachment in await attachments.Query().Where(x => x.ArchivedCardId == archive.Id).ToListAsync())
        {
            attachment.ArchivedCard = null;
            attachment.ArchivedCardId = null;
            attachment.Card = card;
        }
    }

    public Task<IReadOnlyList<string>> DeleteForCardsAsync(IReadOnlyList<int> databaseCardIds) =>
        MarkForDeletionAsync(attachments.Query().Where(x => x.CardId.HasValue && databaseCardIds.Contains(x.CardId.Value)));

    public Task<IReadOnlyList<string>> DeleteForBoardAsync(int boardId, CancellationToken cancellationToken) =>
        MarkForDeletionAsync(attachments.Query().Where(x => (x.Card != null && x.Card.BoardId == boardId)
            || (x.ArchivedCard != null && x.ArchivedCard.BoardId == boardId)), cancellationToken);

    private async Task<IReadOnlyList<string>> MarkForDeletionAsync(
        IQueryable<EntityCardAttachment> query, CancellationToken cancellationToken = default)
    {
        var items = await query.ToListAsync(cancellationToken);
        // Capture Ready paths before changing state. Pending writers are reclaimed at startup.
        var keys = items.Where(x => x.State == AttachmentState.Ready).Select(x => x.StorageKey).ToList();
        foreach (var item in items) { MarkForDeletion(item); }
        return keys;
    }

    public Task<PreparedAttachmentFile> PrepareAsync(Stream content, string fileName, string? contentType,
        int? actorUserId, int? cardId = null, DateTime? createdAtUtc = null, CancellationToken cancellationToken = default) =>
        PrepareFileAsync(content, fileName, contentType, actorUserId, cardId, createdAtUtc, options.MaxUploadByteLength, cancellationToken);

    // Participates in the caller's transaction. The pending row reserves the filename before bytes are written.
    public async Task<EntityCardAttachment> ReserveUploadAsync(string fileName, string? contentType,
        int? actorUserId, int? cardId, DateTime? createdAtUtc = null, CancellationToken cancellationToken = default)
    {
        var record = new EntityCardAttachment
        {
            State = AttachmentState.Pending,
            StorageKey = Guid.NewGuid().ToString("N"),
            OriginalFileName = AttachmentFileMetadata.FileName(fileName),
            ContentType = AttachmentFileMetadata.ContentType(contentType),
            CreatedByUserId = actorUserId,
            CreatedAtUtc = createdAtUtc ?? DateTime.UtcNow,
            CardId = cardId
        };
        record.NormalisedFileName = record.OriginalFileName.ToUpperInvariant();
        if (cardId.HasValue && await attachments.Query().AnyAsync(
            x => x.CardId == cardId && x.NormalisedFileName == record.NormalisedFileName, cancellationToken))
        {
            throw new AttachmentNameConflictException(record.OriginalFileName);
        }
        attachments.Add(record);
        return record;
    }

    private async Task<PreparedAttachmentFile> PrepareFileAsync(Stream content, string fileName, string? contentType,
        int? actorUserId, int? cardId, DateTime? createdAtUtc, long? maxByteLength, CancellationToken cancellationToken)
    {
        EntityCardAttachment record;
        using (scopes.SuppressAmbientContext())
        using (var scope = scopes.CreateWithTransaction(System.Data.IsolationLevel.Serializable))
        {
            record = await ReserveUploadAsync(fileName, contentType, actorUserId, cardId, createdAtUtc, cancellationToken);
            await scope.SaveChangesAsync(cancellationToken);
        }

        var prepared = new PreparedAttachmentFile(record.Id, record.StorageKey);
        try
        {
            return await WritePreparedAsync(prepared, content, maxByteLength, null, cancellationToken);
        }
        catch
        {
            await AbandonAsync(record.Id);
            throw;
        }
    }

    public async Task<PreparedAttachmentFile> WritePreparedAsync(PreparedAttachmentFile prepared, Stream content,
        long? maxByteLength, long? expectedByteLength, CancellationToken cancellationToken)
    {
        await using var target = storage.Create(prepared.StorageKey);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long length = 0;
        int count;
        while ((count = await content.ReadAsync(buffer, cancellationToken)) != 0)
        {
            length += count;
            if (maxByteLength.HasValue && length > maxByteLength.Value) { throw new AttachmentSizeException(maxByteLength.Value); }
            if (expectedByteLength.HasValue && length > expectedByteLength.Value)
            {
                throw new AttachmentLengthException(expectedByteLength.Value, length);
            }
            hash.AppendData(buffer, 0, count);
            await target.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
        }
        if (expectedByteLength.HasValue && length != expectedByteLength.Value)
        {
            throw new AttachmentLengthException(expectedByteLength.Value, length);
        }
        await target.FlushAsync(cancellationToken);
        prepared.ByteLength = length;
        prepared.Sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
        return prepared;
    }

    // Caller assigns the final owner and commits in the same transaction.
    public EntityCardAttachment Publish(PreparedAttachmentFile file)
    {
        var record = attachments.Get(file.Id);
        if (record is null || record.State != AttachmentState.Pending) { throw new AttachmentOwnerChangedException(); }
        record.State = AttachmentState.Ready;
        record.ByteLength = file.ByteLength;
        record.Sha256 = file.Sha256;
        return record;
    }

    // Participates in the caller's transaction. Retain the row until its file is gone.
    public static void MarkForDeletion(EntityCardAttachment record)
    {
        record.State = AttachmentState.PendingDeletion;
        record.Card = null;
        record.CardId = null;
        record.ArchivedCard = null;
        record.ArchivedCardId = null;
    }

    public async Task AbandonAsync(int id)
    {
        using var suppressed = scopes.SuppressAmbientContext();
        string key;
        using (var scope = scopes.CreateWithTransaction(System.Data.IsolationLevel.Serializable))
        {
            var record = attachments.Get(id);
            if (record is null || record.State == AttachmentState.Ready) { return; }
            MarkForDeletion(record);
            await scope.SaveChangesAsync();
            key = record.StorageKey;
        }
        await DeleteFilesAsync([key]);
    }

    // Only call before serving requests. No other instance may be using this storage.
    public async Task<int> CleanupAtStartupAsync(CancellationToken cancellationToken = default)
    {
        using var suppressed = scopes.SuppressAmbientContext();
        List<string> keys;
        using (var scope = scopes.Create())
        {
            var records = await attachments.Query().Where(x => x.State != AttachmentState.Ready).ToListAsync(cancellationToken);
            foreach (var record in records) { MarkForDeletion(record); }
            await scope.SaveChangesAsync(cancellationToken);
            keys = records.Select(x => x.StorageKey).ToList();
        }
        return await DeleteFilesAsync(keys, cancellationToken);
    }

    // Normal deletion targets only records committed by that operation.
    // Pending writers are excluded by the caller; startup reclaims those paths.
    public async Task<int> DeleteFilesAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken = default,
        bool retainRecords = false)
    {
        using var suppressed = scopes.SuppressAmbientContext();
        var deleted = 0;
        foreach (var key in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var scope = scopes.Create();
            var record = await attachments.Query().SingleOrDefaultAsync(
                x => x.StorageKey == key && x.State == AttachmentState.PendingDeletion, cancellationToken);
            if (record is null) { continue; }
            try
            {
                storage.Delete(key);
                if (record.ThumbnailStorageKey is not null) { storage.Delete(record.ThumbnailStorageKey); }
            }
            catch (DirectoryNotFoundException) { /* No file remains to remove. */ }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                record.LastError = exception.Message;
                await scope.SaveChangesAsync(cancellationToken);
                logger?.LogError(exception, "Could not delete attachment {AttachmentId}; retained for next startup.", record.Id);
                continue;
            }
            if (!retainRecords)
            {
                attachments.Remove(record);
                await scope.SaveChangesAsync(cancellationToken);
            }
            deleted++;
        }
        return deleted;
    }

    public async Task<CardAttachmentCopy> PrepareCopyAsync(int boardId, int cardId, int actorUserId, CancellationToken cancellationToken)
    {
        // Creation may already have an ambient scope containing the validated draft.
        using var suppressed = scopes.SuppressAmbientContext();
        EntityBoardCard source;
        List<EntityCardAttachment> originals;
        using (var scope = scopes.CreateReadOnly())
        {
            if (!await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.BoardAccess)
                || !await authorisation.HasPermissionAsync(boardId, actorUserId, BoardPermission.CardCreate))
            {
                throw new UnauthorizedAccessException("You do not have permission to duplicate this card.");
            }
            source = await cards.GetWithTagsAndBoardAsync(boardId, cardId) ?? throw new AttachmentOwnerChangedException();
            originals = await attachments.Query().Where(x => x.CardId == source.Id && x.State == AttachmentState.Ready)
                .AsNoTracking().OrderBy(x => x.Id).ToListAsync(cancellationToken);
        }
        var preparedFiles = new List<PreparedAttachmentFile>();
        foreach (var original in originals)
        {
            await using var input = storage.OpenRead(original.StorageKey);
            // Existing files are not subject to the admission limit for new uploads.
            var prepared = await PrepareFileAsync(input, original.OriginalFileName, original.ContentType, actorUserId,
                null, null, null, cancellationToken);
            preparedFiles.Add(prepared);
            if (prepared.Sha256 != original.Sha256 || prepared.ByteLength != original.ByteLength)
            {
                throw new InvalidDataException("An attachment failed its integrity check.");
            }
        }
        return new CardAttachmentCopy(source.Id, boardId, cardId, originals.Select(x => x.Id).ToList(), preparedFiles);
    }

    // Called inside the card creation transaction, after its first write lock.
    public async Task AttachCopyAsync(CardAttachmentCopy copy, EntityBoardCard target, int actorUserId)
    {
        if (!await authorisation.HasPermissionAsync(copy.BoardId, actorUserId, BoardPermission.BoardAccess)
            || !await authorisation.HasPermissionAsync(copy.BoardId, actorUserId, BoardPermission.CardCreate)
            || !await cards.Query().AnyAsync(x => x.Id == copy.SourceId && x.BoardId == copy.BoardId && x.BoardCardId == copy.CardNumber))
        {
            throw new AttachmentOwnerChangedException();
        }
        var currentIds = await attachments.Query().Where(x => x.CardId == copy.SourceId && x.State == AttachmentState.Ready)
            .OrderBy(x => x.Id).Select(x => x.Id).ToListAsync();
        if (!currentIds.SequenceEqual(copy.OriginalAttachmentIds)) { throw new AttachmentOwnerChangedException(); }
        foreach (var prepared in copy.Files)
        {
            var attachment = Publish(prepared);
            attachment.Card = target;
        }
    }

    public static CardAttachmentDto ToDto(EntityCardAttachment attachment) =>
        new(attachment.Id, attachment.OriginalFileName, attachment.ContentType, attachment.ByteLength,
            attachment.CreatedAtUtc, attachment.CreatedByUserId, attachment.ThumbnailStorageKey is not null);

    public async Task PublishUploadEventsAsync(int boardId, int cardId, int attachmentId)
    {
        using var scope = scopes.CreateReadOnly();
        var card = await cards.GetWithTagsAndBoardAsync(boardId, cardId)
            ?? throw new InvalidOperationException("Published attachment card is unavailable.");
        var attachment = await attachments.Query().SingleAsync(
            x => x.Id == attachmentId && x.CardId == card.Id && x.State == AttachmentState.Ready);
        await events.CardUpdatedAsync(boardId, await CardDtoEnrichment.EnrichAssignedUserImageAsync(card.ToCardDto(), images));
        await events.AttachmentAddedAsync(boardId, cardId, ToDto(attachment));
    }

    private async Task TryStoreUploadThumbnailAsync(int attachmentId, Stream content, string? contentType,
        CancellationToken cancellationToken)
    {
        byte[] bytes;
        try { bytes = await ReadThumbnailAsync(content, contentType, cancellationToken); }
        catch (Exception exception) when (exception is AttachmentSizeException or UnsupportedAttachmentImageException
                                          or AttachmentImageDimensionsException)
        {
            return;
        }

        var key = Guid.NewGuid().ToString("N");
        var published = false;
        try
        {
            await WriteThumbnailAsync(key, bytes, cancellationToken);
            using (scopes.SuppressAmbientContext())
            using (var scope = scopes.Create())
            {
                var attachment = attachments.Get(attachmentId);
                if (attachment is null || attachment.State != AttachmentState.Pending) { return; }
                attachment.ThumbnailStorageKey = key;
                await scope.SaveChangesAsync(cancellationToken);
                published = true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(exception, "Could not store optional thumbnail for attachment {AttachmentId}.", attachmentId);
        }
        finally
        {
            if (!published) { DeleteStagedThumbnail(key); }
        }
    }

    private async Task<byte[]> ReadThumbnailAsync(Stream content, string? contentType, CancellationToken cancellationToken)
    {
        if (!string.Equals(AttachmentFileMetadata.ContentType(contentType), "image/png", StringComparison.Ordinal))
        {
            throw new UnsupportedAttachmentImageException();
        }
        using var buffer = new MemoryStream();
        var bytes = new byte[81920];
        int count;
        while ((count = await content.ReadAsync(bytes, cancellationToken)) != 0)
        {
            if (buffer.Length + count > options.MaxThumbnailByteLength)
            {
                throw new AttachmentSizeException(options.MaxThumbnailByteLength);
            }
            await buffer.WriteAsync(bytes.AsMemory(0, count), cancellationToken);
        }
        buffer.Position = 0;
        var info = AttachmentImageInspector.Inspect(buffer);
        if (info.ContentType != "image/png") { throw new UnsupportedAttachmentImageException(); }
        if (info.Width > options.MaxThumbnailEdgeLength || info.Height > options.MaxThumbnailEdgeLength)
        {
            throw new AttachmentImageDimensionsException($"Thumbnail image must be no more than {options.MaxThumbnailEdgeLength} pixels per edge.");
        }
        return buffer.ToArray();
    }

    private async Task<bool> IsSupportedImageAsync(string storageKey, CancellationToken cancellationToken)
    {
        try
        {
            await using var content = storage.OpenRead(storageKey);
            if (!content.CanSeek)
            {
                using var buffer = new MemoryStream();
                await content.CopyToAsync(buffer, cancellationToken);
                AttachmentImageInspector.InspectOriginal(buffer);
            }
            else { AttachmentImageInspector.InspectOriginal(content); }
            return true;
        }
        catch (Exception exception) when (exception is UnsupportedAttachmentImageException or AttachmentImageDimensionsException
                                          or FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    private bool ThumbnailFileExists(string storageKey)
    {
        try
        {
            using var content = storage.OpenRead(storageKey);
            return true;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private async Task WriteThumbnailAsync(string storageKey, byte[] bytes, CancellationToken cancellationToken)
    {
        await using var target = storage.Create(storageKey);
        await target.WriteAsync(bytes, cancellationToken);
        await target.FlushAsync(cancellationToken);
    }

    private void DeleteStagedThumbnail(string storageKey)
    {
        try { storage.Delete(storageKey); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(exception, "Could not remove staged thumbnail {StorageKey}.", storageKey);
        }
    }

}

public sealed class AttachmentOwnerChangedException : Exception;

public sealed class PreparedAttachmentFile(int id, string storageKey)
{
    public int Id { get; } = id;
    public string StorageKey { get; } = storageKey;
    public long ByteLength { get; internal set; }
    public string Sha256 { get; internal set; } = string.Empty;
}

public sealed class AttachmentSizeException(long limit) : Exception($"Attachment must be {limit} bytes or smaller.");

public sealed class AttachmentLengthException(long expected, long actual)
    : Exception($"Attachment length must be exactly {expected} bytes; received {actual} bytes.");

public sealed class AttachmentNameConflictException(string fileName) : Exception($"An attachment named '{fileName}' already exists on this card.");
