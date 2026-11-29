using BoardOil.Abstractions;
using BoardOil.Abstractions.Attachment;
using BoardOil.Abstractions.Board;
using BoardOil.Abstractions.Card;
using BoardOil.Abstractions.Column;
using BoardOil.Contracts.Board;
using BoardOil.Contracts.Card;
using BoardOil.Services.Attachment;
using BoardOil.Services.Card;
using BoardOil.Services.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using BoardOil.Data.Abstractions.Entities;
using Xunit;

namespace BoardOil.Services.Tests;

public sealed class CardAttachmentServiceTests : TestBaseDb, IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "boardoil-attachment-service-" + Guid.NewGuid().ToString("N"));
    protected override void ConfigureTestServices(IServiceCollection services) =>
        services.AddSingleton(new AttachmentStorageOptions { RootPath = _root });
    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(_root)) { Directory.Delete(_root, true); }
    }

    [Fact]
    public async Task Upload_ShouldPublishReadyMetadata()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");

        var result = await ResolveService<ICardAttachmentService>().UploadAsync(board.BoardId, card.BoardCardId, ActorUserId,
            "original.unknown", null, new MemoryStream([0, 255, 3]));

        Assert.True(result.Success, result.Message);
        var stored = await DbContextForAssert.CardAttachments.SingleAsync();
        Assert.Equal(card.Id, stored.CardId);
        Assert.Equal(AttachmentState.Ready, stored.State);
        Assert.Null(stored.ArchivedCardId);
        Assert.Equal("original.unknown", stored.OriginalFileName);
        Assert.Equal("application/octet-stream", stored.ContentType);
        Assert.Empty(await DbContextForAssert.TemporaryBoardPackages.ToListAsync());
        var events = Assert.IsType<TestBoardEvents>(ResolveService<IBoardEvents>());
        Assert.Equal((board.BoardId, card.BoardCardId, result.Data!), Assert.Single(events.AttachmentAddedEvents));
        Assert.Empty(events.AttachmentDeletedEvents);
        Assert.Empty(events.ResyncRequestedBoardIds);
    }

    [Fact]
    public async Task ListFirstImagesByCard_ShouldReturnFirstSupportedLiveAttachmentPerCard()
    {
        var board = CreateBoard()
            .AddColumn("Todo")
            .AddCard("First")
            .AddCard("Second")
            .Build();
        var firstCard = board.GetCard("First");
        var secondCard = board.GetCard("Second");
        var service = ResolveService<ICardAttachmentService>();
        Assert.True((await service.UploadAsync(board.BoardId, firstCard.BoardCardId, ActorUserId,
            "notes.txt", null, new MemoryStream([1]))).Success);
        var firstImage = await service.UploadAsync(board.BoardId, firstCard.BoardCardId, ActorUserId,
            "first.JPG", "image/jpeg", new MemoryStream(Png(3, 2)),
            new MemoryStream(Png(3, 2)), "image/png");
        Assert.True(firstImage.Success, firstImage.Message);
        Assert.True((await service.UploadAsync(board.BoardId, firstCard.BoardCardId, ActorUserId,
            "later.png", "image/png", new MemoryStream(Png(3, 2)))).Success);
        var secondImage = await service.UploadAsync(board.BoardId, secondCard.BoardCardId, ActorUserId,
            "second.webp", "image/webp", new MemoryStream(Png(3, 2)));
        Assert.True(secondImage.Success, secondImage.Message);

        var query = ResolveService<IBoardAttachmentImageQueryService>();
        var all = await query.ListFirstByCardAsync(board.BoardId, null, ActorUserId);
        var filtered = await query.ListFirstByCardAsync(
            board.BoardId, [secondCard.BoardCardId], ActorUserId);

        Assert.True(all.Success, all.Message);
        Assert.Equal(2, all.Data!.Count);
        Assert.Equal(firstImage.Data!.Id, all.Data[0].AttachmentId);
        Assert.Equal(firstCard.BoardCardId, all.Data[0].CardId);
        Assert.True(all.Data[0].HasThumbnail);
        var onlyFiltered = Assert.Single(filtered.Data!);
        Assert.Equal(secondImage.Data!.Id, onlyFiltered.AttachmentId);
        Assert.Equal(secondCard.BoardCardId, onlyFiltered.CardId);
    }

    [Theory]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("Report.PDF", "report.pdf")]
    [InlineData("résumé.txt", "RÉSUMÉ.TXT")]
    public async Task Upload_WhenFilenameExistsIgnoringCase_ShouldRejectWithoutChangingOriginal(string originalName, string duplicateName)
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();
        var original = await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId, originalName, null, new MemoryStream([1]));

        var result = await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId, duplicateName, null, new MemoryStream([2]));

        Assert.Equal(409, result.StatusCode);
        Assert.Contains("already exists", result.Message);
        var retained = await DbContextForAssert.CardAttachments.SingleAsync();
        Assert.Equal(original.Data!.Id, retained.Id);
        Assert.Equal(originalName, retained.OriginalFileName);
        Assert.Single(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
        Assert.Single(Assert.IsType<TestBoardEvents>(ResolveService<IBoardEvents>()).AttachmentAddedEvents);
    }

    [Fact]
    public async Task Upload_WhenSameFilenameIsStillUploading_ShouldRejectSecondUpload()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();
        await using var input = new BeforeReadStream(async () =>
        {
            var second = await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId, "FILE.BIN", null, new MemoryStream([2]));
            Assert.Equal(409, second.StatusCode);
        });

        var first = await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId, "file.bin", null, input);

        Assert.True(first.Success, first.Message);
        Assert.Equal(AttachmentState.Ready, (await DbContextForAssert.CardAttachments.SingleAsync()).State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Database_ShouldEnforceUniqueFilenameForLiveAndArchivedOwners(bool archived)
    {
        var (boardId, cardId, _) = await ArrangeAttachment();
        if (archived)
        {
            Assert.True((await ResolveService<ICardArchiveService>().ArchiveCardAsync(boardId, cardId, ActorUserId)).Success);
        }
        var original = await DbContextForArrange.CardAttachments.AsNoTracking().SingleAsync();
        original.Id = 0;
        original.StorageKey = Guid.NewGuid().ToString("N");
        original.OriginalFileName = original.OriginalFileName.ToUpperInvariant();
        DbContextForArrange.CardAttachments.Add(original);

        await Assert.ThrowsAsync<DbUpdateException>(() => DbContextForArrange.SaveChangesAsync());
    }

    [Fact]
    public async Task Delete_ShouldPublishAttachmentDeletedWithoutBoardResync()
    {
        var (boardId, cardId, attachment) = await ArrangeAttachment();

        var result = await ResolveService<ICardAttachmentService>().DeleteAsync(boardId, cardId, attachment.Id, ActorUserId);

        Assert.True(result.Success, result.Message);
        Assert.Empty(await DbContextForAssert.CardAttachments.ToListAsync());
        var events = Assert.IsType<TestBoardEvents>(ResolveService<IBoardEvents>());
        Assert.Equal((boardId, cardId, attachment.Id), Assert.Single(events.AttachmentDeletedEvents));
        Assert.Empty(events.ResyncRequestedBoardIds);
    }

    [Fact]
    public async Task Delete_ShouldRemoveOriginalAndThumbnailFiles()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var uploaded = await ResolveService<ICardAttachmentService>().UploadAsync(
            board.BoardId, card.BoardCardId, ActorUserId, "image.png", "image/png",
            new MemoryStream(Png(3, 2)), new MemoryStream(Png(3, 2)), "image/png");
        Assert.True(uploaded.Success, uploaded.Message);
        Assert.Equal(2, Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Count());

        var result = await ResolveService<ICardAttachmentService>()
            .DeleteAsync(board.BoardId, card.BoardCardId, uploaded.Data!.Id, ActorUserId);

        Assert.True(result.Success, result.Message);
        Assert.Empty(await DbContextForAssert.CardAttachments.ToListAsync());
        Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteFromBoard_ShouldRemoveFilesAndKeepOwningCardContent(bool archived)
    {
        const string description = "![Image](image.png)";
        var board = CreateBoard().AddColumn("Todo").AddCard("Card", description).Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();
        var uploaded = await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId, "image.png", "image/png",
            new MemoryStream(Png(3, 2)), new MemoryStream(Png(3, 2)), "image/png");
        Assert.True(uploaded.Success, uploaded.Message);
        string? snapshot = null;
        if (archived)
        {
            Assert.True((await ResolveService<ICardArchiveService>().ArchiveCardAsync(board.BoardId, card.BoardCardId, ActorUserId)).Success);
            snapshot = await DbContextForAssert.ArchivedCards.Select(x => x.SnapshotJson).SingleAsync();
        }
        var events = Assert.IsType<TestBoardEvents>(ResolveService<IBoardEvents>());
        events.CardUpdatedEvents.Clear();

        var result = await service.DeleteFromBoardAsync(board.BoardId, uploaded.Data!.Id, ActorUserId);

        Assert.True(result.Success, result.Message);
        Assert.Empty(await DbContextForAssert.CardAttachments.ToListAsync());
        Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
        Assert.Equal((board.BoardId, card.BoardCardId, uploaded.Data.Id), Assert.Single(events.AttachmentDeletedEvents));
        if (archived)
        {
            Assert.Equal(snapshot, await DbContextForAssert.ArchivedCards.Select(x => x.SnapshotJson).SingleAsync());
            Assert.Empty(events.CardUpdatedEvents);
        }
        else
        {
            Assert.Equal(description, (await DbContextForAssert.Cards.SingleAsync()).Description);
            Assert.Equal(description, Assert.Single(events.CardUpdatedEvents).Card.Description);
        }
        Assert.Equal(404, (await service.DownloadAsync(board.BoardId, uploaded.Data.Id, ActorUserId)).StatusCode);
        Assert.Equal(404, (await service.ViewThumbnailAsync(board.BoardId, uploaded.Data.Id, ActorUserId)).StatusCode);
        Assert.Equal(0, (await ResolveService<IBoardAttachmentInventoryService>().ListAsync(board.BoardId, ActorUserId)).Data!.TotalCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DeleteFromBoard_ShouldRequireCurrentOwnerMembership(bool archived, bool contributor)
    {
        var (boardId, cardId, attachment) = await ArrangeAttachment();
        if (archived) { Assert.True((await ResolveService<ICardArchiveService>().ArchiveCardAsync(boardId, cardId, ActorUserId)).Success); }
        var membership = await DbContextForArrange.BoardMembers.SingleAsync(x => x.BoardId == boardId);
        if (contributor) { membership.Role = BoardMemberRole.Contributor; }
        else { DbContextForArrange.BoardMembers.Remove(membership); }
        await DbContextForArrange.SaveChangesAsync();

        var result = await ResolveService<ICardAttachmentService>().DeleteFromBoardAsync(boardId, attachment.Id, ActorUserId);

        Assert.Equal(403, result.StatusCode);
        Assert.Equal(attachment.Id, (await DbContextForAssert.CardAttachments.SingleAsync()).Id);
        Assert.Single(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
        Assert.Empty(Assert.IsType<TestBoardEvents>(ResolveService<IBoardEvents>()).AttachmentDeletedEvents);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteFromBoard_ShouldRejectAttachmentsOwnedByAnotherBoard(bool archived)
    {
        var (boardId, cardId, attachment) = await ArrangeAttachment();
        if (archived) { Assert.True((await ResolveService<ICardArchiveService>().ArchiveCardAsync(boardId, cardId, ActorUserId)).Success); }
        var otherBoard = CreateBoard("Other").Build();

        var result = await ResolveService<ICardAttachmentService>().DeleteFromBoardAsync(otherBoard.BoardId, attachment.Id, ActorUserId);

        Assert.Equal(404, result.StatusCode);
        Assert.Single(await DbContextForAssert.CardAttachments.ToListAsync());
        Assert.Single(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Archive_ShouldTransferOwnerAndKeepAttachmentDownloadable()
    {
        var (boardId, cardId, attachment) = await ArrangeAttachment();

        var result = await ResolveService<ICardArchiveService>().ArchiveCardAsync(boardId, cardId, ActorUserId);

        Assert.True(result.Success, result.Message);
        var stored = await DbContextForAssert.CardAttachments.SingleAsync();
        Assert.Equal(attachment.Id, stored.Id);
        Assert.Null(stored.CardId);
        Assert.NotNull(stored.ArchivedCardId);
        var download = await ResolveService<ICardAttachmentService>().DownloadAsync(boardId, attachment.Id, ActorUserId);
        Assert.True(download.Success, download.Message);
        await using var content = download.Data!.Content;
        Assert.Equal(3, content.Length);
    }

    [Fact]
    public async Task Restore_ShouldTransferSameAttachmentBackToLiveCard()
    {
        var (boardId, cardId, attachment) = await ArrangeAttachment();
        var archive = ResolveService<ICardArchiveService>();
        Assert.True((await archive.ArchiveCardAsync(boardId, cardId, ActorUserId)).Success);

        var result = await archive.UnarchiveCardAsync(boardId, cardId, ActorUserId);

        Assert.True(result.Success, result.Message);
        var stored = await DbContextForAssert.CardAttachments.SingleAsync();
        Assert.Equal(attachment.Id, stored.Id);
        Assert.NotNull(stored.CardId);
        Assert.Null(stored.ArchivedCardId);
        Assert.Empty(await DbContextForAssert.TemporaryBoardPackages.ToListAsync());
    }

    [Fact]
    public async Task Duplicate_ShouldPreserveDraftAndCreateIndependentFiles()
    {
        var (boardId, cardId, _) = await ArrangeAttachment();

        var result = await ResolveService<ICardService>().DuplicateCardAsync(boardId, cardId,
            new CreateCardRequest(null, "Edited duplicate", "edited description", []), ActorUserId);

        Assert.True(result.Success, result.Message);
        Assert.Equal("Edited duplicate", result.Data!.Title);
        Assert.Equal("edited description", result.Data.Description);
        var items = await DbContextForAssert.CardAttachments.OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(2, items.Count);
        Assert.NotEqual(items[0].CardId, items[1].CardId);
        Assert.NotEqual(items[0].StorageKey, items[1].StorageKey);
        Assert.Equal(items[0].Sha256, items[1].Sha256);
        Assert.Equal(items[0].OriginalFileName, items[1].OriginalFileName);
        Assert.Empty(await DbContextForAssert.TemporaryBoardPackages.ToListAsync());
    }

    [Fact]
    public async Task Duplicate_ShouldLeaveDerivedThumbnailForBackfill()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var uploaded = await ResolveService<ICardAttachmentService>().UploadAsync(
            board.BoardId, card.BoardCardId, ActorUserId, "image.png", "image/png",
            new MemoryStream(Png(3, 2)), new MemoryStream(Png(3, 2)), "image/png");
        Assert.True(uploaded.Success, uploaded.Message);

        var duplicate = await ResolveService<ICardService>().DuplicateCardAsync(board.BoardId, card.BoardCardId,
            new CreateCardRequest(null, "Duplicate", "", []), ActorUserId);

        Assert.True(duplicate.Success, duplicate.Message);
        var records = await DbContextForAssert.CardAttachments.OrderBy(x => x.Id).ToListAsync();
        Assert.NotNull(records[0].ThumbnailStorageKey);
        Assert.Null(records[1].ThumbnailStorageKey);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("column")]
    [InlineData("type")]
    public async Task Duplicate_WhenDraftIsInvalid_ShouldNotPrepareAnyCopies(string invalidField)
    {
        var (boardId, cardId, _) = await ArrangeAttachment();
        var request = new CreateCardRequest(null, "Duplicate", "", []);
        request = invalidField switch
        {
            "title" => request with { Title = "" },
            "column" => request with { BoardColumnId = int.MaxValue },
            _ => request with { CardTypeId = int.MaxValue }
        };

        var result = await ResolveService<ICardService>().DuplicateCardAsync(boardId, cardId, request, ActorUserId);

        Assert.Equal(400, result.StatusCode);
        Assert.Single(await DbContextForAssert.CardAttachments.ToListAsync());
        Assert.Single(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
        Assert.Single(await DbContextForAssert.Cards.ToListAsync());
    }

    [Fact]
    public async Task Duplicate_AfterUploadLimitIsLowered_ShouldStillCopyExistingAttachments()
    {
        var (boardId, cardId, _) = await ArrangeAttachment();
        var provider = ResolveService<IServiceProvider>();
        var attachments = ActivatorUtilities.CreateInstance<CardAttachmentService>(provider,
            new AttachmentStorageOptions { RootPath = _root, MaxUploadByteLength = 1 });
        var create = ActivatorUtilities.CreateInstance<CreateCardService>(provider, attachments);
        var service = ActivatorUtilities.CreateInstance<CardService>(provider, create);

        var result = await service.DuplicateCardAsync(boardId, cardId, new CreateCardRequest(null, "Duplicate", "", []), ActorUserId);

        Assert.True(result.Success, result.Message);
        var records = await DbContextForAssert.CardAttachments.OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(2, records.Count);
        Assert.Equal(3, records[1].ByteLength);
        Assert.Equal(records[0].Sha256, records[1].Sha256);
        Assert.NotEqual(records[0].StorageKey, records[1].StorageKey);
    }

    [Fact]
    public async Task Duplicate_WhenSourceFileIsMissing_ShouldNotCreatePartialCard()
    {
        var (boardId, cardId, _) = await ArrangeAttachment();
        var key = await DbContextForArrange.CardAttachments.Select(x => x.StorageKey).SingleAsync();
        ResolveService<IAttachmentStorageService>().Delete(key);

        var result = await ResolveService<ICardService>().DuplicateCardAsync(boardId, cardId,
            new CreateCardRequest(null, "Duplicate", "", []), ActorUserId);

        Assert.False(result.Success);
        Assert.Single(await DbContextForAssert.Cards.ToListAsync());
        Assert.Single(await DbContextForAssert.CardAttachments.ToListAsync());
    }

    [Theory]
    [InlineData("card")]
    [InlineData("bulk")]
    [InlineData("bulk-mixed")]
    public async Task ParentDeletion_ShouldQueueAndRemoveOwnedFiles(string operation)
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var boardId = board.BoardId;
        var cardId = board.GetCard("Card").BoardCardId;
        var uploaded = await ResolveService<ICardAttachmentService>().UploadAsync(
            boardId, cardId, ActorUserId, "image.png", "image/png",
            new MemoryStream(Png(3, 2)), new MemoryStream(Png(3, 2)), "image/png");
        Assert.True(uploaded.Success, uploaded.Message);
        var result = operation switch
        {
            "card" => await ResolveService<ICardService>().DeleteCardAsync(boardId, cardId, ActorUserId),
            "bulk" => await ResolveService<BulkDeleteCardsService>().ExecuteAsync(boardId, new([cardId]), ActorUserId),
            _ => await ResolveService<BulkDeleteCardsService>().ExecuteAsync(boardId, new([cardId, 999_999]), ActorUserId)
        };

        Assert.True(result.Success, result.Message);
        Assert.Empty(await DbContextForAssert.CardAttachments.ToListAsync());
        Assert.Empty(await DbContextForAssert.TemporaryBoardPackages.ToListAsync());
        Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteBoard_ShouldRetainLiveAndArchivedAttachments(bool archived)
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var cardId = board.GetCard("Card").BoardCardId;
        var attachments = ResolveService<ICardAttachmentService>();
        var uploaded = await attachments.UploadAsync(
            board.BoardId, cardId, ActorUserId, "image.png", "image/png",
            new MemoryStream(Png(3, 2)), new MemoryStream(Png(3, 2)), "image/png");
        Assert.True(uploaded.Success, uploaded.Message);
        if (archived)
        {
            Assert.True((await ResolveService<ICardArchiveService>().ArchiveCardAsync(board.BoardId, cardId, ActorUserId)).Success);
        }
        var originalFiles = Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        Assert.Equal(2, originalFiles.Count);

        var result = await ResolveService<IBoardService>().DeleteBoardAsync(board.BoardId, ActorUserId);

        Assert.True(result.Success, result.Message);
        var attachment = await DbContextForAssert.CardAttachments.SingleAsync();
        Assert.Equal(uploaded.Data!.Id, attachment.Id);
        Assert.Equal(AttachmentState.Ready, attachment.State);
        Assert.Equal(archived, attachment.ArchivedCardId.HasValue);
        Assert.All(originalFiles, file => Assert.Equal(file.Value, File.ReadAllBytes(file.Key)));
        Assert.Equal(403, (await attachments.DownloadAsync(board.BoardId, attachment.Id, ActorUserId)).StatusCode);
    }

    [Fact]
    public async Task RestoreBoard_ShouldRecoverCardNumbersRolesAndArchivedAttachmentBytes()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Live").AddCard("Archived").Build();
        var liveCard = board.GetCard("Live");
        var archivedCard = board.GetCard("Archived");
        var contributor = new EntityUser
        {
            UserName = "contributor",
            Email = "contributor@example.test",
            PasswordHash = "test-hash",
            Role = UserRole.Standard,
            IsActive = true
        };
        DbContextForArrange.Users.Add(contributor);
        await DbContextForArrange.SaveChangesAsync();
        var systemBoards = ResolveService<ISystemBoardService>();
        Assert.True((await systemBoards.AddMemberAsync(board.BoardId, new AddBoardMemberRequest(contributor.Id, "Contributor"))).Success);

        byte[] bytes = [0, 255, 42];
        var attachments = ResolveService<ICardAttachmentService>();
        var uploaded = await attachments.UploadAsync(
            board.BoardId, archivedCard.BoardCardId, ActorUserId, "notes.bin", null, new MemoryStream(bytes));
        Assert.True(uploaded.Success, uploaded.Message);
        var archive = ResolveService<ICardArchiveService>();
        Assert.True((await archive.ArchiveCardAsync(board.BoardId, archivedCard.BoardCardId, ActorUserId)).Success);
        var boards = ResolveService<IBoardService>();
        Assert.True((await boards.DeleteBoardAsync(board.BoardId, ActorUserId)).Success);

        var restored = await systemBoards.RestoreBoardAsync(board.BoardId);

        Assert.True(restored.Success, restored.Message);
        Assert.Equal(board.BoardId, restored.Data!.Id);
        Assert.Empty((await systemBoards.GetDeletedBoardsAsync()).Data!);
        Assert.Equal("Owner", (await boards.GetBoardAsync(board.BoardId, ActorUserId)).Data!.CurrentUserRole);
        Assert.Equal("Contributor", (await boards.GetBoardAsync(board.BoardId, contributor.Id)).Data!.CurrentUserRole);
        var cards = ResolveService<ICardService>();
        Assert.Equal("Live", (await cards.GetCardAsync(board.BoardId, liveCard.BoardCardId, contributor.Id)).Data!.Title);
        Assert.Equal("Archived", (await archive.GetArchivedCardAsync(board.BoardId, archivedCard.BoardCardId, contributor.Id)).Data!.Title);
        var added = await cards.CreateCardAsync(board.BoardId, new CreateCardRequest(null, "After restore", "", []), contributor.Id);
        Assert.True(added.Success, added.Message);
        Assert.Equal(archivedCard.BoardCardId + 1, added.Data!.Id);
        var download = await attachments.DownloadAsync(board.BoardId, uploaded.Data!.Id, contributor.Id);
        Assert.True(download.Success, download.Message);
        await using var content = download.Data!.Content;
        using var restoredBytes = new MemoryStream();
        await content.CopyToAsync(restoredBytes);
        Assert.Equal(bytes, restoredBytes.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteColumn_ShouldPreserveAttachmentsAndFiles(bool archived)
    {
        // Arrange
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var columnId = board.GetColumn("Todo").Id;
        var card = board.GetCard("Card");
        var uploaded = await ResolveService<ICardAttachmentService>().UploadAsync(
            board.BoardId, card.BoardCardId, ActorUserId, "image.png", "image/png",
            new MemoryStream(Png(3, 2)), new MemoryStream(Png(3, 2)), "image/png");
        Assert.True(uploaded.Success, uploaded.Message);
        if (archived)
        {
            Assert.True((await ResolveService<ICardArchiveService>().ArchiveCardAsync(board.BoardId, card.BoardCardId, ActorUserId)).Success);
        }
        var originalFiles = Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        Assert.Equal(2, originalFiles.Count);

        // Act
        var result = await ResolveService<IColumnService>().DeleteColumnAsync(board.BoardId, columnId, ActorUserId);

        // Assert
        Assert.Equal(archived, result.Success);
        if (archived)
        {
            Assert.Empty(await DbContextForAssert.Columns.ToListAsync());
            Assert.Single(await DbContextForAssert.ArchivedCards.ToListAsync());
        }
        else
        {
            Assert.Equal(400, result.StatusCode);
            Assert.Equal(["Column must be empty before it can be deleted."], result.ValidationErrors!["id"]);
            Assert.Single(await DbContextForAssert.Columns.ToListAsync());
            Assert.Single(await DbContextForAssert.Cards.ToListAsync());
            var events = Assert.IsType<TestBoardEvents>(ResolveService<IBoardEvents>());
            Assert.Empty(events.ColumnDeletedEvents);
            Assert.Empty(events.AttachmentDeletedEvents);
        }
        var attachment = await DbContextForAssert.CardAttachments.SingleAsync();
        Assert.Equal(uploaded.Data!.Id, attachment.Id);
        Assert.Equal(AttachmentState.Ready, attachment.State);
        Assert.Equal(originalFiles.Count, Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Count());
        foreach (var (path, bytes) in originalFiles)
        {
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        }
    }

    [Fact]
    public async Task Download_WhenWrongBoard_ShouldNotExposeFile()
    {
        var (_, _, attachment) = await ArrangeAttachment();
        var other = CreateBoard("Other").AddColumn("Todo").Build();

        var result = await ResolveService<ICardAttachmentService>().DownloadAsync(other.BoardId, attachment.Id, ActorUserId);

        Assert.False(result.Success);
        Assert.Equal(404, result.StatusCode);
    }

    public static TheoryData<string, byte[], string, int, int> SupportedImageData => new()
    {
        { "image.png", Png(3, 2), "image/png", 3, 2 },
        { "image.jpg", Jpeg(3, 2), "image/jpeg", 3, 2 },
        { "image.webp", WebP(3, 2), "image/webp", 3, 2 },
        { "image.gif", Gif(3, 2), "image/gif", 3, 2 }
    };

    [Theory]
    [MemberData(nameof(SupportedImageData))]
    public async Task ViewImage_ShouldDetectSupportedFormatAndIgnoreClaimedContentType(
        string fileName, byte[] bytes, string expectedContentType, int expectedWidth, int expectedHeight)
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();
        Assert.True((await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId,
            fileName, "text/html", new MemoryStream(bytes))).Success);

        var result = await service.ViewImageAsync(board.BoardId, card.BoardCardId, false,
            fileName.ToUpperInvariant(), ActorUserId);

        Assert.True(result.Success, result.Message);
        await using var content = result.Data!.Content;
        Assert.Equal(expectedContentType, result.Data.ContentType);
        Assert.Equal(expectedWidth, result.Data.Width);
        Assert.Equal(expectedHeight, result.Data.Height);
        Assert.Equal(bytes, await ReadAllAsync(content));
    }

    [Fact]
    public async Task ViewImage_WhenAttachmentIsNotAnImage_ShouldRejectWithoutServingClaimedType()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();
        Assert.True((await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId,
            "not-image.png", "image/png", new MemoryStream("<script>alert(1)</script>"u8.ToArray()))).Success);

        var result = await service.ViewImageAsync(board.BoardId, card.BoardCardId, false, "not-image.png", ActorUserId);

        Assert.Equal(415, result.StatusCode);
        Assert.Null(result.Data);
    }

    [Theory]
    [InlineData(10_001, 1)]
    [InlineData(5_000, 4_000)]
    public async Task ViewImage_WhenWithinMegapixelLimit_ShouldServeOriginal(int width, int height)
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();
        Assert.True((await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId,
            "wide.png", null, new MemoryStream(Png(width, height)))).Success);

        var result = await service.ViewImageAsync(board.BoardId, card.BoardCardId, false, "wide.png", ActorUserId);

        Assert.True(result.Success, result.Message);
        await using var content = result.Data!.Content;
        Assert.Equal(width, result.Data.Width);
        Assert.Equal(height, result.Data.Height);
    }

    [Fact]
    public async Task ViewImage_WhenOverMegapixelLimit_ShouldRejectInlineImage()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();
        Assert.True((await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId,
            "large.png", "image/png", new MemoryStream(Png(5_000, 4_001)))).Success);

        var result = await service.ViewImageAsync(board.BoardId, card.BoardCardId, false, "large.png", ActorUserId);

        Assert.Equal(422, result.StatusCode);
        Assert.Contains("20 megapixels", result.Message);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Download_WhenImageExceedsMegapixelLimit_ShouldServeOriginalWithoutThumbnail()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();
        var image = Png(5_000, 4_001);
        var uploaded = await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId,
            "large.png", "image/png", new MemoryStream(image), new MemoryStream(Png(2, 2)), "image/png");
        Assert.True(uploaded.Success, uploaded.Message);
        Assert.False(uploaded.Data!.HasThumbnail);

        var result = await service.DownloadAsync(board.BoardId, uploaded.Data.Id, ActorUserId);

        Assert.True(result.Success, result.Message);
        await using var content = result.Data!.Content;
        Assert.Equal(image, await ReadAllAsync(content));
    }

    [Fact]
    public async Task ViewImage_ShouldResolveArchivedOwnerByOriginalCardNumber()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();
        Assert.True((await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId,
            "archived.png", null, new MemoryStream(Png(2, 2)))).Success);
        Assert.True((await ResolveService<ICardArchiveService>().ArchiveCardAsync(
            board.BoardId, card.BoardCardId, ActorUserId)).Success);

        var result = await service.ViewImageAsync(board.BoardId, card.BoardCardId, true, "archived.png", ActorUserId);

        Assert.True(result.Success, result.Message);
        await result.Data!.Content.DisposeAsync();
    }

    [Fact]
    public async Task Upload_WithValidThumbnail_ShouldPublishAndServeTrackedPng()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var thumbnail = Png(3, 2);
        var service = ResolveService<ICardAttachmentService>();

        var uploaded = await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId,
            "image.png", "image/png", new MemoryStream(Png(30, 20)), new MemoryStream(thumbnail), "image/png");

        Assert.True(uploaded.Success, uploaded.Message);
        Assert.True(uploaded.Data!.HasThumbnail);
        var listed = Assert.Single((await service.ListAsync(board.BoardId, card.BoardCardId, false, ActorUserId)).Data!.Items);
        Assert.True(listed.HasThumbnail);
        var result = await service.ViewThumbnailAsync(board.BoardId, uploaded.Data.Id, ActorUserId);
        Assert.True(result.Success, result.Message);
        await using var content = result.Data!.Content;
        Assert.Equal(thumbnail, await ReadAllAsync(content));
        Assert.NotNull((await DbContextForAssert.CardAttachments.SingleAsync()).ThumbnailStorageKey);
    }

    [Theory]
    [InlineData("application/octet-stream", 2, 2)]
    [InlineData("image/png", 201, 1)]
    public async Task Upload_WithInvalidOptionalThumbnail_ShouldStillPublishOriginal(
        string thumbnailContentType, int thumbnailWidth, int thumbnailHeight)
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();

        var uploaded = await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId,
            "image.png", "image/png", new MemoryStream(Png(3, 2)),
            new MemoryStream(Png(thumbnailWidth, thumbnailHeight)), thumbnailContentType);

        Assert.True(uploaded.Success, uploaded.Message);
        Assert.False(uploaded.Data!.HasThumbnail);
        Assert.Equal(404, (await service.ViewThumbnailAsync(board.BoardId, uploaded.Data.Id, ActorUserId)).StatusCode);
    }

    [Fact]
    public async Task PutThumbnail_ShouldBackfillOnceWithoutChangingCardStateAndSurviveArchive()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();
        var uploaded = await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId,
            "image.png", "image/png", new MemoryStream(Png(30, 20)));
        Assert.True(uploaded.Success, uploaded.Message);
        var timestamp = await DbContextForAssert.Cards.Where(x => x.Id == card.Id).Select(x => x.CardUpdatedUtc).SingleAsync();
        var events = Assert.IsType<TestBoardEvents>(ResolveService<IBoardEvents>());
        var cardEventCount = events.CardUpdatedEvents.Count;
        var attachmentEventCount = events.AttachmentAddedEvents.Count;
        var thumbnail = Png(3, 2);

        var results = await Task.WhenAll(
            service.PutThumbnailAsync(board.BoardId, uploaded.Data!.Id, ActorUserId, "image/png", new MemoryStream(thumbnail)),
            service.PutThumbnailAsync(board.BoardId, uploaded.Data.Id, ActorUserId, "image/png", new MemoryStream(thumbnail)));

        Assert.All(results, result => Assert.True(result.Success, result.Message));
        var stored = await DbContextForAssert.CardAttachments.SingleAsync();
        Assert.NotNull(stored.ThumbnailStorageKey);
        Assert.Equal(timestamp, await DbContextForAssert.Cards.Where(x => x.Id == card.Id).Select(x => x.CardUpdatedUtc).SingleAsync());
        Assert.Equal(cardEventCount, events.CardUpdatedEvents.Count);
        Assert.Equal(attachmentEventCount, events.AttachmentAddedEvents.Count);
        Assert.True((await ResolveService<ICardArchiveService>()
            .ArchiveCardAsync(board.BoardId, card.BoardCardId, ActorUserId)).Success);
        var archived = await service.ViewThumbnailAsync(board.BoardId, uploaded.Data.Id, ActorUserId);
        Assert.True(archived.Success, archived.Message);
        await archived.Data!.Content.DisposeAsync();
    }

    [Theory]
    [InlineData("image/jpeg", 2, 2, 415)]
    [InlineData("image/png", 201, 1, 422)]
    public async Task PutThumbnail_ShouldRejectInvalidTypeOrDimensions(
        string contentType, int width, int height, int statusCode)
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();
        var uploaded = await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId,
            "image.png", "image/png", new MemoryStream(Png(3, 2)));

        var result = await service.PutThumbnailAsync(board.BoardId, uploaded.Data!.Id, ActorUserId,
            contentType, new MemoryStream(Png(width, height)));

        Assert.Equal(statusCode, result.StatusCode);
        Assert.Null((await DbContextForAssert.CardAttachments.SingleAsync()).ThumbnailStorageKey);
    }

    [Fact]
    public async Task PutThumbnail_WhenTrackedFileIsMissing_ShouldReplaceIt()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var service = ResolveService<ICardAttachmentService>();
        var uploaded = await service.UploadAsync(board.BoardId, card.BoardCardId, ActorUserId,
            "image.png", "image/png", new MemoryStream(Png(3, 2)));
        var thumbnail = Png(2, 2);
        Assert.True((await service.PutThumbnailAsync(board.BoardId, uploaded.Data!.Id, ActorUserId,
            "image/png", new MemoryStream(thumbnail))).Success);
        var key = await DbContextForAssert.CardAttachments.Select(x => x.ThumbnailStorageKey).SingleAsync();
        ResolveService<IAttachmentStorageService>().Delete(key!);

        var result = await service.PutThumbnailAsync(board.BoardId, uploaded.Data.Id, ActorUserId,
            "image/png", new MemoryStream(thumbnail));

        Assert.True(result.Success, result.Message);
        var viewed = await service.ViewThumbnailAsync(board.BoardId, uploaded.Data.Id, ActorUserId);
        Assert.True(viewed.Success, viewed.Message);
        await viewed.Data!.Content.DisposeAsync();
    }

    [Fact]
    public async Task Delete_WhenArchived_ShouldRequireRestore()
    {
        var (boardId, cardId, attachment) = await ArrangeAttachment();
        Assert.True((await ResolveService<ICardArchiveService>().ArchiveCardAsync(boardId, cardId, ActorUserId)).Success);

        var result = await ResolveService<ICardAttachmentService>().DeleteAsync(boardId, cardId, attachment.Id, ActorUserId);

        Assert.False(result.Success);
        Assert.Single(await DbContextForAssert.CardAttachments.ToListAsync());
        Assert.Empty(Assert.IsType<TestBoardEvents>(ResolveService<IBoardEvents>()).AttachmentDeletedEvents);
    }

    private async Task<(int BoardId, int CardId, CardAttachmentDto Attachment)> ArrangeAttachment()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var cardId = board.GetCard("Card").BoardCardId;
        var uploaded = await ResolveService<ICardAttachmentService>().UploadAsync(board.BoardId, cardId, ActorUserId,
            "file.bin", "application/octet-stream", new MemoryStream([1, 2, 3]));
        Assert.True(uploaded.Success, uploaded.Message);
        return (board.BoardId, cardId, uploaded.Data!);
    }

    [Fact]
    public async Task Transfer_ShouldRetainAttachmentAndRequireDestinationBoardAccess()
    {
        var (boardId, cardId, attachment) = await ArrangeAttachment();
        var destination = CreateBoard("Destination").AddColumn("Todo").Build();
        var transferred = await ResolveService<ICardService>().TransferCardAsync(boardId, cardId,
            new TransferCardRequest(destination.BoardId, destination.GetColumn("Todo").Id, CardTransferPolicies.DestinationDefaults), ActorUserId);

        Assert.True(transferred.Success, transferred.Message);
        var service = ResolveService<ICardAttachmentService>();
        Assert.Equal(404, (await service.DownloadAsync(boardId, attachment.Id, ActorUserId)).StatusCode);
        var download = await service.DownloadAsync(destination.BoardId, attachment.Id, ActorUserId);
        Assert.True(download.Success, download.Message);
        await download.Data!.Content.DisposeAsync();
        Assert.Equal(attachment.Id, Assert.Single((await service.ListAsync(destination.BoardId, transferred.Data!.Card.Id, false, ActorUserId)).Data!.Items).Id);
        await DbContextForArrange.BoardMembers.Where(x => x.BoardId == destination.BoardId).ExecuteDeleteAsync();
        Assert.Equal(403, (await service.DownloadAsync(destination.BoardId, attachment.Id, ActorUserId)).StatusCode);
    }

    [Fact]
    public async Task NonMember_ShouldNotListUploadDownloadOrDelete()
    {
        var (boardId, cardId, attachment) = await ArrangeAttachment();
        await DbContextForArrange.BoardMembers.ExecuteDeleteAsync();
        var service = ResolveService<ICardAttachmentService>();

        Assert.Equal(403, (await service.ListAsync(boardId, cardId, false, ActorUserId)).StatusCode);
        Assert.Equal(403, (await service.UploadAsync(boardId, cardId, ActorUserId, "file", null, new MemoryStream([1]))).StatusCode);
        Assert.Equal(403, (await service.DownloadAsync(boardId, attachment.Id, ActorUserId)).StatusCode);
        Assert.Equal(403, (await service.ViewImageAsync(boardId, cardId, false, "file.bin", ActorUserId)).StatusCode);
        Assert.Equal(403, (await service.ViewThumbnailAsync(boardId, attachment.Id, ActorUserId)).StatusCode);
        Assert.Equal(403, (await service.PutThumbnailAsync(boardId, attachment.Id, ActorUserId,
            "image/png", new MemoryStream(Png(1, 1)))).StatusCode);
        Assert.Equal(403, (await service.DeleteAsync(boardId, cardId, attachment.Id, ActorUserId)).StatusCode);
        Assert.Single(await DbContextForAssert.CardAttachments.ToListAsync());
        Assert.Empty(await DbContextForAssert.TemporaryBoardPackages.ToListAsync());
    }

    [Fact]
    public async Task Upload_WhenCardArchivedDuringCopy_ShouldRejectPublication()
    {
        var (boardId, cardId, _) = await ArrangeAttachment();
        await using var input = new BeforeReadStream(async () =>
        {
            var archived = await ResolveService<ICardArchiveService>().ArchiveCardAsync(boardId, cardId, ActorUserId);
            Assert.True(archived.Success, archived.Message);
        });

        var result = await ResolveService<ICardAttachmentService>().UploadAsync(boardId, cardId, ActorUserId, "late.bin", null, input);

        Assert.Equal(409, result.StatusCode);
        Assert.Single(await DbContextForAssert.CardAttachments.Where(x => x.State == AttachmentState.Ready).ToListAsync());
        Assert.Empty(await DbContextForAssert.CardAttachments.Where(x => x.State == AttachmentState.PendingDeletion).ToListAsync());
        Assert.Single(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Duplicate_WhenDatabaseRejectsCard_ShouldRollbackPublicationAndLeavePendingRecord()
    {
        var (boardId, cardId, _) = await ArrangeAttachment();
        await DbContextForArrange.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER reject_duplicate BEFORE INSERT ON Cards WHEN NEW.Title = 'Rejected'
            BEGIN SELECT RAISE(ABORT, 'Simulated persistence failure'); END;
            """);

        await Assert.ThrowsAsync<DbUpdateException>(() => ResolveService<ICardService>().DuplicateCardAsync(boardId, cardId,
            new CreateCardRequest(null, "Rejected", "", []), ActorUserId));

        Assert.Single(await DbContextForAssert.Cards.ToListAsync());
        Assert.Single(await DbContextForAssert.CardAttachments.Where(x => x.State == AttachmentState.Ready).ToListAsync());
        Assert.Single(await DbContextForAssert.CardAttachments.Where(x => x.State == AttachmentState.Pending).ToListAsync());
    }

    [Fact]
    public async Task PendingUpload_ShouldNotBeListedDownloadedOrCopiedBeforePublication()
    {
        var board = CreateBoard().AddColumn("Todo").AddCard("Card").Build();
        var card = board.GetCard("Card");
        var pending = await ResolveService<CardAttachmentService>().PrepareAsync(new MemoryStream([1]),
            "pending.bin", null, ActorUserId, card.Id);
        var service = ResolveService<ICardAttachmentService>();

        var listed = await service.ListAsync(board.BoardId, card.BoardCardId, false, ActorUserId);
        var download = await service.DownloadAsync(board.BoardId, pending.Id, ActorUserId);
        var duplicate = await ResolveService<ICardService>().DuplicateCardAsync(board.BoardId, card.BoardCardId,
            new CreateCardRequest(null, "Duplicate", "", []), ActorUserId);

        Assert.Empty(listed.Data!.Items);
        Assert.Equal(404, download.StatusCode);
        Assert.True(duplicate.Success, duplicate.Message);
        Assert.Single(await DbContextForAssert.CardAttachments.ToListAsync());
        Assert.Empty((await service.ListAsync(board.BoardId, duplicate.Data!.Id, false, ActorUserId)).Data!.Items);
    }

    [Fact]
    public async Task ParentDeletion_DuringUpload_ShouldRejectPublicationAndDeleteStagedFile()
    {
        var (boardId, cardId, _) = await ArrangeAttachment();
        await using var input = new BeforeReadStream(async () =>
        {
            Assert.True((await ResolveService<ICardService>().DeleteCardAsync(boardId, cardId, ActorUserId)).Success);
        });

        var result = await ResolveService<ICardAttachmentService>().UploadAsync(boardId, cardId, ActorUserId, "late.bin", null, input);

        Assert.Equal(409, result.StatusCode);
        Assert.Empty(await DbContextForAssert.CardAttachments.ToListAsync());
        Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    private sealed class BeforeReadStream(Func<Task> beforeRead) : MemoryStream([1, 2, 3])
    {
        private bool _called;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_called) { _called = true; await beforeRead(); }
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    private static byte[] Png(int width, int height)
    {
        var bytes = new byte[24];
        byte[] signature = [137, 80, 78, 71, 13, 10, 26, 10];
        signature.CopyTo(bytes, 0);
        bytes[11] = 13;
        "IHDR"u8.CopyTo(bytes.AsSpan(12));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), (uint)width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), (uint)height);
        return bytes;
    }

    private static byte[] Jpeg(int width, int height) =>
        [0xff, 0xd8, 0xff, 0xc0, 0x00, 0x07, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width];

    private static byte[] Gif(int width, int height) =>
        [.. "GIF89a"u8.ToArray(), (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8)];

    private static byte[] WebP(int width, int height)
    {
        var bytes = new byte[30];
        "RIFF"u8.CopyTo(bytes);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 22);
        "WEBPVP8X"u8.CopyTo(bytes.AsSpan(8));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 10);
        WriteUInt24LittleEndian(bytes.AsSpan(24), (uint)(width - 1));
        WriteUInt24LittleEndian(bytes.AsSpan(27), (uint)(height - 1));
        return bytes;
    }

    private static void WriteUInt24LittleEndian(Span<byte> target, uint value)
    {
        target[0] = (byte)value;
        target[1] = (byte)(value >> 8);
        target[2] = (byte)(value >> 16);
    }

    private static async Task<byte[]> ReadAllAsync(Stream content)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer);
        return buffer.ToArray();
    }
}
