using BoardOil.Data.Abstractions.DataAccess;
using BoardOil.Data.Abstractions.Entities;

namespace BoardOil.Data.Abstractions.Card;

public enum CardSearchField
{
    ExternalUrl
}

public enum CardSearchOperator
{
    Exact,
    Contains
}

public sealed record CardSearchCriterion(
    CardSearchField Field,
    CardSearchOperator Operator,
    string Value);

public enum CardSearchFilterField
{
    Column,
    Tag,
    Slick
}

public sealed record CardSearchFilterOption(int Id, string Name);

public sealed record ResolvedCardSearchFilter(int[] ColumnIds, int[] TagIds, int[] SlickIds);

public sealed record CardTextSearchMatch(
    int BoardCardId,
    string Title,
    int ColumnId,
    int CardTypeId,
    string? ExternalUrl,
    IReadOnlyList<string> TagNames,
    string? SlickName);

public interface ICardRepository : IRepositoryBase<EntityBoardCard>
{
    Task<EntityBoardCard?> GetWithTagsAndBoardAsync(int boardId, int boardCardId);
    Task<IReadOnlyList<EntityBoardCard>> GetWithTagsAndBoardByIdsAsync(int boardId, IReadOnlyList<int> boardCardIds);
    Task<IReadOnlyList<EntityBoardCard>> GetByBoardAndCardTypeAsync(int boardId, int cardTypeId);
    Task<bool> ColumnExistsAsync(int columnId);
    Task<IReadOnlyList<EntityBoardCard>> GetCardsInColumnOrderedAsync(int columnId);
    Task<IReadOnlyList<EntityBoardCard>> GetCardsForColumnsOrderedAsync(IReadOnlyList<int> columnIds);
    Task<IReadOnlyList<EntityBoardCard>> SearchAsync(int boardId, IReadOnlyList<CardSearchCriterion> criteria);
    Task<IReadOnlyList<CardSearchFilterOption>> FindFilterOptionsAsync(
        int boardId, CardSearchFilterField field, int[] ids, string[] normalisedNames, CancellationToken cancellationToken);
    Task<(IReadOnlyList<CardTextSearchMatch> Cards, int TotalCount)> SearchLiveCardsAsync(
        int boardId, string? query, ResolvedCardSearchFilter filter, int offset, int limit, CancellationToken cancellationToken = default);
}
