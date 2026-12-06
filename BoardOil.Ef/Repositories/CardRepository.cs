using BoardOil.Abstractions.DataAccess;
using BoardOil.Data.Abstractions.Card;
using BoardOil.Data.Abstractions.Entities;
using BoardOil.Ef.Functions;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace BoardOil.Ef.Repositories;

public sealed class CardRepository(IAmbientDbContextLocator ambientDbContextLocator)
    : RepositoryBase<EntityBoardCard>(ambientDbContextLocator), ICardRepository
{
    public Task<EntityBoardCard?> GetWithTagsAndBoardAsync(int boardId, int boardCardId) =>
        DbSet
            .Include(x => x.CardType)
            .Include(x => x.AssignedUser)
            .Include(x => x.Slick)
            .Include(x => x.CardTags)
                .ThenInclude(x => x.Tag)
            .Include(x => x.BoardColumn)
            .FirstOrDefaultAsync(x => x.BoardId == boardId && x.BoardCardId == boardCardId);

    public async Task<IReadOnlyList<EntityBoardCard>> GetWithTagsAndBoardByIdsAsync(
        int boardId,
        IReadOnlyList<int> boardCardIds)
    {
        if (boardCardIds.Count == 0)
        {
            return Array.Empty<EntityBoardCard>();
        }

        return await DbSet
            .Where(x => x.BoardId == boardId && boardCardIds.Contains(x.BoardCardId))
            .AsSplitQuery()
            .Include(x => x.CardType)
            .Include(x => x.AssignedUser)
            .Include(x => x.Slick)
            .Include(x => x.CardTags)
                .ThenInclude(x => x.Tag)
            .Include(x => x.Comments)
                .ThenInclude(x => x.AuthorUser)
            .Include(x => x.BoardColumn)
            .ToListAsync();
    }

    public async Task<IReadOnlyList<EntityBoardCard>> GetByBoardAndCardTypeAsync(int boardId, int cardTypeId) =>
        await DbSet
            .Where(x => x.CardTypeId == cardTypeId && x.BoardColumn.BoardId == boardId)
            .ToListAsync();

    public Task<bool> ColumnExistsAsync(int columnId) =>
        DbContext.Columns.AnyAsync(x => x.Id == columnId);

    public async Task<IReadOnlyList<EntityBoardCard>> GetCardsInColumnOrderedAsync(int columnId) =>
        await DbSet
            .Where(x => x.BoardColumnId == columnId)
            .OrderBy(x => x.SortKey)
            .Include(x => x.CardType)
            .Include(x => x.AssignedUser)
            .Include(x => x.Slick)
            .Include(x => x.CardTags)
                .ThenInclude(x => x.Tag)
            .ToListAsync();

    public async Task<IReadOnlyList<EntityBoardCard>> GetCardsForColumnsOrderedAsync(IReadOnlyList<int> columnIds)
    {
        if (columnIds.Count == 0)
        {
            return Array.Empty<EntityBoardCard>();
        }

        return await DbSet
            .Where(x => columnIds.Contains(x.BoardColumnId))
            .OrderBy(x => x.SortKey)
            .Include(x => x.CardType)
            .Include(x => x.AssignedUser)
            .Include(x => x.Slick)
            .Include(x => x.CardTags)
                .ThenInclude(x => x.Tag)
            .ToListAsync();
    }

    public async Task<IReadOnlyList<CardSearchFilterOption>> FindFilterOptionsAsync(
        int boardId, CardSearchFilterField field, int[] ids, string[] normalisedNames, CancellationToken cancellationToken)
    {
        var options = field switch
        {
            CardSearchFilterField.Column => DbContext.Columns.Where(column => column.BoardId == boardId)
                .Select(column => new { column.Id, Name = column.Title, NormalisedName = SqliteStringFunctions.UpperInvariant(column.Title.Trim())! }),
            CardSearchFilterField.Tag => DbContext.Tags.Where(tag => tag.BoardId == boardId)
                .Select(tag => new { tag.Id, tag.Name, tag.NormalisedName }),
            CardSearchFilterField.Slick => DbContext.Slicks.Where(slick => slick.BoardId == boardId)
                .Select(slick => new { slick.Id, slick.Name, slick.NormalisedName }),
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };

        if (normalisedNames.Length == 0)
        {
            options = options.Where(option => ids.Contains(option.Id));
        }
        else if (ids.Length == 0)
        {
            options = options.Where(option => normalisedNames.Contains(option.NormalisedName));
        }
        else
        {
            options = options.Where(option => ids.Contains(option.Id) || normalisedNames.Contains(option.NormalisedName));
        }

        return await options.Select(option => new CardSearchFilterOption(option.Id, option.Name))
            .ToListAsync(cancellationToken);
    }

    public async Task<(IReadOnlyList<CardTextSearchMatch> Cards, int TotalCount)> SearchLiveCardsAsync(
        int boardId,
        string? query,
        ResolvedCardSearchFilter filter,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var matches = DbSet.AsNoTracking().Where(card => card.BoardId == boardId);
        if (query is not null)
        {
            // SQLite lower/LIKE only case-fold ASCII. REGEXP supports Unicode and escaping keeps the match literal.
            var pattern = "(?i)" + Regex.Escape(query);
            matches = matches.Where(card => card.BoardCardId.ToString().Contains(query) ||
                Regex.IsMatch(card.Title, pattern) || Regex.IsMatch(card.Description, pattern) ||
                (card.ExternalUrl != null && Regex.IsMatch(card.ExternalUrl, pattern)));
        }
        if (filter.ColumnIds.Length > 0)
        {
            matches = matches.Where(card => filter.ColumnIds.Contains(card.BoardColumnId));
        }
        if (filter.TagIds.Length > 0)
        {
            matches = matches.Where(card => card.CardTags.Any(link => filter.TagIds.Contains(link.TagId)));
        }
        if (filter.SlickIds.Length > 0)
        {
            matches = matches.Where(card => card.SlickId.HasValue && filter.SlickIds.Contains(card.SlickId.Value));
        }

        var totalCount = await matches.CountAsync(cancellationToken);
        var cards = await matches
            .OrderBy(card => card.BoardColumn.SortKey)
            .ThenBy(card => card.BoardColumnId)
            .ThenBy(card => card.SortKey)
            .ThenBy(card => card.BoardCardId)
            .Skip(offset)
            .Take(limit)
            .Select(card => new CardTextSearchMatch(
                card.BoardCardId,
                card.Title,
                card.BoardColumnId,
                card.CardTypeId,
                card.ExternalUrl,
                card.CardTags.OrderBy(link => link.Tag.Name).ThenBy(link => link.TagId)
                    .Select(link => link.Tag.Name).ToList(),
                card.Slick == null ? null : card.Slick.Name))
            .ToListAsync(cancellationToken);

        return (cards, totalCount);
    }

    public async Task<IReadOnlyList<EntityBoardCard>> SearchAsync(
        int boardId,
        IReadOnlyList<CardSearchCriterion> criteria)
    {
        var cards = await DbSet
            .Where(x => x.BoardColumn.BoardId == boardId)
            .OrderBy(x => x.BoardColumn.SortKey)
            .ThenBy(x => x.SortKey)
            .Include(x => x.CardType)
            .Include(x => x.AssignedUser)
            .Include(x => x.Slick)
            .Include(x => x.CardTags)
                .ThenInclude(x => x.Tag)
            .ToListAsync();

        return cards
            .Where(card => criteria.All(criterion => MatchesSearchCriterion(card, criterion)))
            .ToList();
    }

    private static bool MatchesSearchCriterion(
        EntityBoardCard card,
        CardSearchCriterion criterion)
    {
        if (criterion.Field != CardSearchField.ExternalUrl)
        {
            throw new ArgumentOutOfRangeException(nameof(criterion), criterion.Field, "Unsupported card search field.");
        }

        if (criterion.Operator == CardSearchOperator.Exact)
        {
            return string.Equals(card.ExternalUrl, criterion.Value, StringComparison.Ordinal);
        }

        if (criterion.Operator == CardSearchOperator.Contains)
        {
            return card.ExternalUrl?.Contains(criterion.Value, StringComparison.OrdinalIgnoreCase) == true;
        }

        throw new ArgumentOutOfRangeException(nameof(criterion), criterion.Operator, "Unsupported card search operator.");
    }

}
