using System.Data;
using BoardOil.Abstractions;
using BoardOil.Abstractions.Board;
using BoardOil.Abstractions.Card;
using BoardOil.Abstractions.DataAccess;
using BoardOil.Contracts.Card;
using BoardOil.Contracts.Common;
using BoardOil.Data.Abstractions.Board;
using BoardOil.Data.Abstractions.Card;
using BoardOil.Data.Abstractions.CardType;
using BoardOil.Data.Abstractions.Column;
using BoardOil.Data.Abstractions.Entities;
using BoardOil.Data.Abstractions.Image;
using BoardOil.Data.Abstractions.Tag;
using BoardOil.Data.Abstractions.Slick;
using BoardOil.Services.Style;

namespace BoardOil.Services.Card;

public sealed class UpdateCardService(
    IBoardRepository boardRepository,
    ICardRepository cardRepository,
    ICardTypeRepository cardTypeRepository,
    IColumnRepository columnRepository,
    ITagRepository tagRepository,
    ISlickRepository slickRepository,
    IImageRepository imageRepository,
    IBoardAuthorisationService boardAuthorisationService,
    ICardValidator validator,
    UpdateCardPlanner planner,
    CardMoveOrderPlanner orderPlanner,
    SlickCohesionPlacementResolver cohesionPlacementResolver,
    IBoardEvents boardEvents,
    IBoardStyleDefaultService styleDefaultService,
    IDbContextScopeFactory scopeFactory)
{
    private readonly ITagRepository _tagRepository = tagRepository;

    public async Task<ApiResult<CardDto>> ExecuteAsync(int boardId, int id, CardChanges changes, int actorUserId)
    {
        using var scope = scopeFactory.CreateWithTransaction(IsolationLevel.Serializable);

        var hasUpdatePermission = await boardAuthorisationService.HasPermissionAsync(boardId, actorUserId, BoardPermission.CardUpdate);
        if (!hasUpdatePermission)
        {
            return ApiErrors.Forbidden("You do not have permission for this action.");
        }

        var existingCard = await cardRepository.GetWithTagsAndBoardAsync(boardId, id);
        if (existingCard is null)
        {
            return ApiErrors.NotFound("Card not found.");
        }

        if (changes.BoardColumnId is int explicitColumnId && explicitColumnId != existingCard.BoardColumnId)
        {
            var hasMovePermission = await boardAuthorisationService.HasPermissionAsync(boardId, actorUserId, BoardPermission.CardMove);
            if (!hasMovePermission)
            {
                return ApiErrors.Forbidden("You do not have permission for this action.");
            }
        }

        var saved = await SaveAsync(existingCard, changes);
        if (!saved.Success)
        {
            return new(false, null, saved.StatusCode, saved.Message, saved.ValidationErrors);
        }

        await scope.SaveChangesAsync();
        CardDto dto;
        bool cardStillExists;
        using (scopeFactory.CreateReadOnly(DbContextScopeOption.ForceCreateNew))
        {
            var currentCard = await cardRepository.GetWithTagsAndBoardAsync(boardId, id);
            cardStillExists = currentCard is not null;
            dto = await CardDtoEnrichment.EnrichAssignedUserImageAsync((currentCard ?? existingCard).ToCardDto(), imageRepository);
        }

        var saveResult = saved.Data!;
        if (cardStillExists && saveResult.Moved)
        {
            await boardEvents.CardMovedAsync(boardId, dto);
        }
        else if (cardStillExists)
        {
            await boardEvents.CardUpdatedAsync(boardId, dto);
        }
        if (saveResult.ResyncRequired)
        {
            await boardEvents.ResyncRequestedAsync(boardId);
        }
        else if (saveResult.CreatedTags)
        {
            await boardEvents.TagsChangedAsync(boardId);
        }

        return dto;
    }

    internal async Task<ApiResult<CardSaveResult>> SaveAsync(
        EntityBoardCard existingCard, CardChanges changes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var scope = scopeFactory.Create();
        var boardId = existingCard.BoardId;

        var updateValidationErrors = await validator.ValidateUpdateAsync(boardId, changes, existingCard.AssignedUserId);
        if (updateValidationErrors.Count > 0)
        {
            return ApiErrors.ValidationFailed(updateValidationErrors);
        }

        var currentColumnId = existingCard.BoardColumnId;
        var requestedColumnId = changes.BoardColumnId ?? currentColumnId;

        if (changes.BoardColumnId is int updateColumnId)
        {
            var targetColumn = columnRepository.Get(updateColumnId);
            if (targetColumn is null || targetColumn.BoardId != boardId)
            {
                return ApiErrors.ValidationFailed([new ValidationError("boardColumnId", "Column does not exist in board.")]);
            }
        }

        var updatedTitle = changes.Title.Value?.Trim() ?? existingCard.Title;
        var updatedDescription = changes.Description.Value ?? existingCard.Description;
        var updatedExternalUrl = changes.ExternalUrl.IsSpecified
            ? CardExternalUrl.Normalise(changes.ExternalUrl.Value)
            : existingCard.ExternalUrl;
        var tagResolution = changes.TagNames.Value is { } tagNames
            ? await CardTagMutation.ResolveTagsAsync(boardId, tagNames, _tagRepository, styleDefaultService)
            : null;

        EntityCardType? selectedCardType = null;
        if (changes.CardTypeId.Value is int cardTypeId)
        {
            var cardTypeSelection = planner.SelectCardType(await cardTypeRepository.GetByIdInBoardAsync(boardId, cardTypeId));
            if (cardTypeSelection.Error is not null)
            {
                return cardTypeSelection.Error;
            }
            selectedCardType = cardTypeSelection.SelectedCardType;
        }

        var selectedSlick = changes.SlickName.IsSpecified
            ? await CardSlickMutation.ResolveSlickAsync(boardId, changes.SlickName.Value, slickRepository, styleDefaultService)
            : null;

        var movementChanged = requestedColumnId != currentColumnId;
        CardMoveOrderPlan? movementPlan = null;
        if (movementChanged)
        {
            var targetCards = (await cardRepository.GetCardsInColumnOrderedAsync(requestedColumnId))
                .Where(x => x.Id != existingCard.Id)
                .ToList();
            var board = boardRepository.Get(boardId);
            var effectivePositionAfterCardId = cohesionPlacementResolver.ResolveEffectivePositionAfterCardId(
                board?.SlickCohesionModeEnabled ?? true,
                isCrossColumnMove: true,
                requestedPositionAfterCardId: null,
                targetCards,
                [existingCard]);
            movementPlan = orderPlanner.CreatePlan(targetCards, [existingCard], effectivePositionAfterCardId);
            if (movementPlan.Error is not null)
            {
                return movementPlan.Error;
            }
        }

        var assignmentChanged = changes.AssignedUserId.IsSpecified && changes.AssignedUserId.Value != existingCard.AssignedUserId;
        var slickChanged = changes.SlickName.IsSpecified && selectedSlick?.Id != existingCard.SlickId;
        var tagsChanged = tagResolution is not null && planner.TagsChanged(existingCard, tagResolution.Tags);
        var cardTypeChanged = selectedCardType is not null && selectedCardType.Id != existingCard.CardTypeId;
        var metadataChanged = updatedTitle != existingCard.Title
            || updatedDescription != existingCard.Description
            || updatedExternalUrl != existingCard.ExternalUrl
            || tagsChanged
            || cardTypeChanged
            || assignmentChanged
            || slickChanged;
        if (metadataChanged || movementChanged)
        {
            existingCard.CardUpdatedUtc = DateTime.UtcNow;
        }

        existingCard.Title = updatedTitle;
        existingCard.Description = updatedDescription;
        existingCard.ExternalUrl = updatedExternalUrl;
        if (tagsChanged)
        {
            CardTagMutation.ReplaceTags(existingCard, tagResolution!.Tags);
        }

        if (cardTypeChanged)
        {
            existingCard.CardTypeId = selectedCardType!.Id;
            existingCard.CardType = selectedCardType;
        }

        if (assignmentChanged)
        {
            existingCard.AssignedUserId = changes.AssignedUserId.Value;
            existingCard.AssignedUser = null;
        }

        if (slickChanged)
        {
            existingCard.Slick = selectedSlick;
            existingCard.SlickId = selectedSlick?.Id > 0 ? selectedSlick.Id : null;
        }

        if (movementChanged)
        {
            foreach (var assignment in movementPlan!.Assignments)
            {
                assignment.Card.SortKey = assignment.SortKey;
            }

            existingCard.BoardColumnId = requestedColumnId;
        }

        var previousCompleted = existingCard.CompletedChecklistItemCount;
        var previousTotal = existingCard.TotalChecklistItemCount;
        if (changes.Description.IsSpecified)
        {
            CardChecklistCounter.Refresh(existingCard);
        }
        var derivedValuesChanged = previousCompleted != existingCard.CompletedChecklistItemCount
            || previousTotal != existingCard.TotalChecklistItemCount;

        await scope.SaveChangesAsync(cancellationToken);
        return new CardSaveResult(
            metadataChanged || movementChanged || derivedValuesChanged,
            movementChanged, movementPlan?.Renormalised == true, tagResolution?.CreatedTags == true);
    }
}

internal sealed record CardSaveResult(bool Changed, bool Moved, bool ResyncRequired, bool CreatedTags);
