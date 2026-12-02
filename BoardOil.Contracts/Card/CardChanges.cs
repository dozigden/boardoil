namespace BoardOil.Contracts.Card;

public readonly record struct CardFieldChange<T>
{
    public CardFieldChange(T value)
    {
        Value = value;
        IsSpecified = true;
    }

    public T Value { get; }
    public bool IsSpecified { get; }
}

public readonly record struct CardChanges(
    CardFieldChange<string?> Title = default,
    CardFieldChange<string?> Description = default,
    CardFieldChange<IReadOnlyList<string>?> TagNames = default,
    CardFieldChange<int?> CardTypeId = default,
    int? BoardColumnId = null,
    CardFieldChange<int?> AssignedUserId = default,
    CardFieldChange<string?> SlickName = default,
    CardFieldChange<string?> ExternalUrl = default)
{
    public bool HasEdits => Title.IsSpecified || Description.IsSpecified || TagNames.IsSpecified
        || CardTypeId.IsSpecified || BoardColumnId.HasValue || AssignedUserId.IsSpecified
        || SlickName.IsSpecified || ExternalUrl.IsSpecified;

    public static CardChanges FromUpdate(UpdateCardRequest request) => new(
        Title: new(request.Title),
        Description: new(request.Description),
        TagNames: new(request.TagNames),
        CardTypeId: new(request.CardTypeId),
        BoardColumnId: request.BoardColumnId,
        AssignedUserId: new(request.AssignedUserId),
        SlickName: new(request.SlickName),
        ExternalUrl: new(request.ExternalUrl));
}
