using BoardOil.Abstractions;
using BoardOil.Services.Attachment;
using BoardOil.Abstractions.Board;
using BoardOil.Abstractions.Card;
using BoardOil.Abstractions.DataAccess;
using BoardOil.Contracts.Card;
using BoardOil.Contracts.Common;
using BoardOil.Data.Abstractions.Board;
using BoardOil.Data.Abstractions.Card;
using BoardOil.Data.Abstractions.Image;

namespace BoardOil.Services.Card;

public sealed class CardService(
    ICardRepository cardRepository,
    IImageRepository imageRepository,
    IBoardAuthorisationService boardAuthorisationService,
    CreateCardService createCardService,
    UpdateCardService updateCardService,
    MoveCardService moveCardService,
    TransferCardService transferCardService,
    BulkEditCardsService bulkEditCardsService,
    BulkDeleteCardsService bulkDeleteCardsService,
    IBoardEvents boardEvents,
    IDbContextScopeFactory scopeFactory,
    CardAttachmentService attachments) : ICardService
{
    private readonly IBoardEvents _boardEvents = boardEvents;
    private readonly IDbContextScopeFactory _scopeFactory = scopeFactory;

    public async Task<ApiResult<CardDto>> GetCardAsync(int boardId, int id, int actorUserId)
    {
        using var scope = _scopeFactory.CreateReadOnly();

        var hasPermission = await boardAuthorisationService.HasPermissionAsync(boardId, actorUserId, BoardPermission.BoardAccess);
        if (!hasPermission)
        {
            return ApiErrors.Forbidden("You do not have access to this board.");
        }

        var card = await cardRepository.GetWithTagsAndBoardAsync(boardId, id);
        if (card is null)
        {
            return ApiErrors.NotFound("Card not found.");
        }

        return await CardDtoEnrichment.EnrichAssignedUserImageAsync(card.ToCardDto(), imageRepository);
    }

    public async Task<ApiResult<CardTextSearchResultDto>> SearchLiveCardsAsync(
        int boardId,
        CardTextSearchRequest request,
        int actorUserId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var scope = _scopeFactory.CreateReadOnly();
        if (!await boardAuthorisationService.HasPermissionAsync(boardId, actorUserId, BoardPermission.BoardAccess))
        {
            return ApiErrors.Forbidden("You do not have access to this board.");
        }

        var validationErrors = new List<ValidationError>();
        if (request.Query is not null && string.IsNullOrWhiteSpace(request.Query))
        {
            validationErrors.Add(new ValidationError("query", "A non-empty search query is required."));
        }
        if (request.Offset < 0)
        {
            validationErrors.Add(new ValidationError("offset", "Offset must be non-negative."));
        }
        if (request.Limit is < 1 or > 100)
        {
            validationErrors.Add(new ValidationError("limit", "Limit must be between 1 and 100."));
        }
        if (validationErrors.Count > 0)
        {
            return ApiErrors.ValidationFailed(validationErrors);
        }

        var columnIds = await ResolveFilterIdsAsync(boardId, CardSearchFilterField.Column, request.Filter?.Column, validationErrors, cancellationToken);
        var tagIds = await ResolveFilterIdsAsync(boardId, CardSearchFilterField.Tag, request.Filter?.Tag, validationErrors, cancellationToken);
        var slickIds = await ResolveFilterIdsAsync(boardId, CardSearchFilterField.Slick, request.Filter?.Slick, validationErrors, cancellationToken);
        if (validationErrors.Count > 0)
        {
            return ApiErrors.ValidationFailed(validationErrors);
        }

        var resolved = new ResolvedCardSearchFilter(columnIds, tagIds, slickIds);
        var result = await cardRepository.SearchLiveCardsAsync(
            boardId, request.Query, resolved, request.Offset, request.Limit, cancellationToken);
        var cards = result.Cards.Select(card => new CardSearchSummaryDto(
            card.BoardCardId, card.Title, card.ColumnId, card.CardTypeId,
            card.ExternalUrl, card.TagNames, card.SlickName)).ToArray();
        return ApiResults.Ok(new CardTextSearchResultDto(cards, result.TotalCount, request.Offset, request.Limit));
    }

    private async Task<int[]> ResolveFilterIdsAsync(
        int boardId, CardSearchFilterField field, IReadOnlyList<CardFilterValue>? values,
        List<ValidationError> errors, CancellationToken cancellationToken)
    {
        if (values is null || values.Count == 0)
        {
            return [];
        }

        var ids = values.Where(value => value.Id.HasValue).Select(value => value.Id!.Value).Distinct().ToArray();
        var names = values.Where(value => value.Name is not null)
            .Select(value => value.Name!.Trim().ToUpperInvariant()).Distinct().ToArray();
        var boardOptions = await cardRepository.FindFilterOptionsAsync(boardId, field, ids, names, cancellationToken);
        var validIds = boardOptions.Select(option => option.Id).ToHashSet();
        var byName = boardOptions.ToLookup(option => option.Name.Trim(), option => option.Id, StringComparer.OrdinalIgnoreCase);
        var resolvedIds = new HashSet<int>();
        for (var index = 0; index < values.Count; index++)
        {
            var value = values[index];
            if (value.Id is int id && validIds.Contains(id))
            {
                resolvedIds.Add(id);
                continue;
            }
            if (value.Name is string name && byName.Contains(name.Trim()))
            {
                resolvedIds.UnionWith(byName[name.Trim()]);
                continue;
            }

            var display = value.Id?.ToString() ?? $"'{value.Name}'";
            var fieldName = field.ToString().ToLowerInvariant();
            errors.Add(new ValidationError($"filter.{fieldName}[{index}]", $"Unknown {fieldName} {display} on this board."));
        }

        return resolvedIds.ToArray();
    }

    public async Task<ApiResult<IReadOnlyList<CardDto>>> SearchCardsAsync(
        int boardId,
        SearchCardsRequest request,
        int actorUserId)
    {
        using var scope = _scopeFactory.CreateReadOnly();

        var hasPermission = await boardAuthorisationService.HasPermissionAsync(boardId, actorUserId, BoardPermission.BoardAccess);
        if (!hasPermission)
        {
            return ApiErrors.Forbidden("You do not have access to this board.");
        }

        if (request.Filters is null || request.Filters.Count < CardSearchLimits.MinimumFilterCount)
        {
            return ApiErrors.ValidationFailed([
                new ValidationError("filters", "At least one search filter is required.")
            ]);
        }
        if (request.Filters.Count > CardSearchLimits.MaximumFilterCount)
        {
            return ApiErrors.ValidationFailed([
                new ValidationError(
                    "filters",
                    $"No more than {CardSearchLimits.MaximumFilterCount} search filters are allowed.")
            ]);
        }

        var criteria = new List<CardSearchCriterion>();
        var validationErrors = new List<ValidationError>();
        for (var index = 0; index < request.Filters.Count; index++)
        {
            var filter = request.Filters[index];
            var fieldPath = $"filters[{index}]";
            if (filter is null)
            {
                validationErrors.Add(new ValidationError(fieldPath, "Search filter is required."));
                continue;
            }

            var field = filter.Field?.Trim() ?? string.Empty;
            if (!field.Equals(CardSearchFields.ExternalUrl, StringComparison.OrdinalIgnoreCase))
            {
                validationErrors.Add(new ValidationError(
                    $"{fieldPath}.field",
                    $"Search field must be '{CardSearchFields.ExternalUrl}'."));
            }

            var searchOperator = filter.Operator?.Trim() ?? string.Empty;
            CardSearchOperator? parsedOperator = null;
            if (searchOperator.Equals(CardSearchOperators.Exact, StringComparison.OrdinalIgnoreCase))
            {
                parsedOperator = CardSearchOperator.Exact;
            }
            else if (searchOperator.Equals(CardSearchOperators.Contains, StringComparison.OrdinalIgnoreCase))
            {
                parsedOperator = CardSearchOperator.Contains;
            }
            else
            {
                validationErrors.Add(new ValidationError(
                    $"{fieldPath}.operator",
                    $"Search operator must be '{CardSearchOperators.Exact}' or '{CardSearchOperators.Contains}'."));
            }

            var value = filter.Value?.Trim() ?? string.Empty;
            if (value.Length == 0)
            {
                validationErrors.Add(new ValidationError(
                    $"{fieldPath}.value",
                    "Search filter value is required."));
            }

            if (field.Equals(CardSearchFields.ExternalUrl, StringComparison.OrdinalIgnoreCase) &&
                parsedOperator is not null &&
                value.Length > 0)
            {
                criteria.Add(new CardSearchCriterion(
                    CardSearchField.ExternalUrl,
                    parsedOperator.Value,
                    value));
            }
        }

        if (validationErrors.Count > 0)
        {
            return ApiErrors.ValidationFailed(validationErrors);
        }

        var cards = await cardRepository.SearchAsync(boardId, criteria);
        IReadOnlyList<CardDto> cardDtos = cards.Select(x => x.ToCardDto()).ToList();
        var enrichedCards = await CardDtoEnrichment.EnrichAssignedUserImagesAsync(cardDtos, imageRepository);
        return ApiResults.Ok(enrichedCards);
    }

    public async Task<ApiResult<CardDto>> CreateCardAsync(int boardId, CreateCardRequest request, int actorUserId)
    {
        return await createCardService.ExecuteAsync(boardId, request, actorUserId);
    }

    public async Task<ApiResult<CardDto>> DuplicateCardAsync(int boardId, int cardId, CreateCardRequest request, int actorUserId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await createCardService.ExecuteAsync(boardId, request, actorUserId, cardId, cancellationToken);
        }
        catch (UnauthorizedAccessException exception) { return ApiErrors.Forbidden(exception.Message); }
        catch (AttachmentOwnerChangedException) { return new ApiError(409, "The source card or its attachments changed. Reload and retry."); }
        catch (IOException) { return new ApiError(409, "An attachment could not be copied. No duplicate was created."); }
    }

    public Task<ApiResult<CardDto>> UpdateCardAsync(int boardId, int id, UpdateCardRequest request, int actorUserId) =>
        ApplyCardChangesAsync(boardId, id, CardChanges.FromUpdate(request), actorUserId);

    public Task<ApiResult<CardDto>> ApplyCardChangesAsync(int boardId, int id, CardChanges changes, int actorUserId) =>
        updateCardService.ExecuteAsync(boardId, id, changes, actorUserId);

    public async Task<ApiResult<CardDto>> MoveCardAsync(int boardId, int id, MoveCardRequest request, int actorUserId)
    {
        return await moveCardService.ExecuteAsync(boardId, id, request, actorUserId);
    }

    public async Task<ApiResult<TransferCardResultDto>> TransferCardAsync(
        int boardId,
        int id,
        TransferCardRequest request,
        int actorUserId)
    {
        return await transferCardService.ExecuteAsync(boardId, id, request, actorUserId);
    }

    public async Task<ApiResult<IReadOnlyList<CardDto>>> BulkEditCardsAsync(int boardId, BulkEditCardsRequest request, int actorUserId)
    {
        return await bulkEditCardsService.ExecuteAsync(boardId, request, actorUserId);
    }

    public async Task<ApiResult<BulkDeleteCardsSummaryDto>> BulkDeleteCardsAsync(int boardId, BulkDeleteCardsRequest request, int actorUserId)
    {
        return await bulkDeleteCardsService.ExecuteAsync(boardId, request, actorUserId);
    }

    public async Task<ApiResult> DeleteCardAsync(int boardId, int id, int actorUserId)
    {
        using var scope = _scopeFactory.CreateWithTransaction(System.Data.IsolationLevel.Serializable);

        var hasPermission = await boardAuthorisationService.HasPermissionAsync(boardId, actorUserId, BoardPermission.CardDelete);
        if (!hasPermission)
        {
            return ApiErrors.Forbidden("You do not have permission for this action.");
        }

        var card = await cardRepository.GetWithTagsAndBoardAsync(boardId, id);
        if (card is null)
        {
            return ApiResults.Ok();
        }

        var deletedAttachmentKeys = await attachments.DeleteForCardsAsync([card.Id]);
        cardRepository.Remove(card);
        await scope.SaveChangesAsync();
        await attachments.DeleteFilesAsync(deletedAttachmentKeys);
        await _boardEvents.CardDeletedAsync(boardId, card.RequireBoardCardId());

        return ApiResults.Ok();
    }

}
