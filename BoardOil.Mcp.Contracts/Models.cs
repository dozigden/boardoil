using System.Text.Json;
using System.Text.Json.Serialization;
using BoardOil.Contracts.Board;
using BoardOil.Contracts.Card;
using BoardOil.Contracts.Column;
using BoardOil.Contracts.Style;

namespace BoardOil.Mcp.Contracts;

public sealed record McpToolDefinition(
    string Name,
    string Description,
    string InputSchemaJson,
    string OutputSchemaJson,
    string? RequiredScope,
    int DiscoveryOrder,
    McpToolBehaviour Behaviour,
    bool RequiresDiagnostics = false);

public sealed record McpToolBehaviour(
    bool ReadOnly,
    bool Destructive,
    bool Idempotent);

public static class McpToolBehaviours
{
    public static McpToolBehaviour ReadOnly { get; } = new(true, false, true);
    public static McpToolBehaviour NonDestructive { get; } = new(false, false, false);
    public static McpToolBehaviour IdempotentNonDestructive { get; } = new(false, false, true);
    public static McpToolBehaviour Destructive { get; } = new(false, true, false);
    public static McpToolBehaviour IdempotentDestructive { get; } = new(false, true, true);
}

public sealed record McpToolError(
    string Code,
    string Message,
    int StatusCode,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? ValidationErrors = null);

public sealed record McpToolResult<T>(
    bool Success,
    T? Data,
    McpToolError? Error);

public sealed record McpBoardSnapshot(
    int Id,
    string Name,
    string Description,
    McpBoardSettings Settings,
    DateTime UpdatedAtUtc,
    IReadOnlyList<McpColumnSnapshot> Columns);

public sealed record McpBoardSettings(
    bool SlickCohesionModeEnabled,
    bool CardAttachmentThumbnailsEnabled);

public sealed record McpBoardSummary(
    int Id,
    string Name,
    string Description,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    string? CurrentUserRole);

public sealed record McpColumnSnapshot(
    int Id,
    string Title,
    string SortKey,
    IReadOnlyList<McpBoardCardSnapshot> Cards);

public sealed record McpBoardCardSnapshot(
    int Id,
    int ColumnId,
    int CardTypeId,
    string CardTypeName,
    string? CardTypeEmoji,
    string Title,
    string SortKey,
    IReadOnlyList<McpCardTagSnapshot> Tags,
    IReadOnlyList<string> TagNames,
    DateTime CardCreatedUtc,
    DateTime CardUpdatedUtc,
    int? AssignedUserId,
    string? AssignedUserDisplayName,
    int? SlickId,
    McpCardSlickSnapshot? Slick,
    string? ExternalUrl);

public sealed record McpCardSnapshot(
    int Id,
    int ColumnId,
    int CardTypeId,
    string CardTypeName,
    string? CardTypeEmoji,
    string Title,
    string Description,
    string SortKey,
    IReadOnlyList<McpCardTagSnapshot> Tags,
    IReadOnlyList<string> TagNames,
    DateTime CardCreatedUtc,
    DateTime CardUpdatedUtc,
    int? AssignedUserId,
    string? AssignedUserDisplayName,
    int? SlickId,
    McpCardSlickSnapshot? Slick,
    IReadOnlyList<McpCardCommentSnapshot> Comments,
    int CompletedChecklistItemCount,
    int TotalChecklistItemCount,
    string? ExternalUrl)
{
    // Loaded by card_get only. Omit on mutation responses rather than imply an empty attachment list.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CardAttachmentDto>? Attachments { get; init; }
}

public sealed record McpCardCommentSnapshot(
    int Id,
    int CardId,
    int? AuthorUserId,
    string Text,
    DateTime PostedAtUtc,
    string? AuthorDisplayName,
    string? AuthorImageRelativePath,
    DateTime? EditedAtUtc = null);

public sealed record McpArchivedCardSnapshot(
    int Id,
    int ColumnId,
    int CardTypeId,
    string CardTypeName,
    string? CardTypeEmoji,
    string Title,
    string Description,
    string SortKey,
    IReadOnlyList<McpCardTagSnapshot> Tags,
    IReadOnlyList<string> TagNames,
    DateTime CardCreatedUtc,
    DateTime CardUpdatedUtc,
    int? AssignedUserId,
    string? AssignedUserDisplayName,
    int? SlickId,
    McpCardSlickSnapshot? Slick,
    string? ArchivedSlickName,
    StyleDefaultDto? ArchivedSlickStyle,
    IReadOnlyList<McpArchivedCardCommentSnapshot> Comments,
    int CompletedChecklistItemCount,
    int TotalChecklistItemCount,
    string? ExternalUrl,
    DateTime ArchivedAtUtc,
    IReadOnlyList<CardAttachmentDto> Attachments);

public sealed record McpArchivedCardCommentSnapshot(
    string Text,
    DateTime PostedAtUtc,
    int? AuthorUserId,
    string? AuthorDisplayName,
    string? AuthorImageRelativePath,
    DateTime? EditedAtUtc = null);

public sealed record McpArchivedCardSearchResult(
    IReadOnlyList<McpArchivedCardSearchSummary> Cards,
    int TotalCount,
    int Offset,
    int Limit);

public sealed record McpArchivedCardSearchSummary(
    int Id,
    string Title,
    IReadOnlyList<string> TagNames,
    DateTime ArchivedAtUtc);

public sealed record McpCardTagSnapshot(
    int Id,
    string Name,
    string StyleName,
    string StylePropertiesJson,
    string? Emoji);

public sealed record McpCardSlickSnapshot(
    int Id,
    string Name,
    string StyleName,
    string StylePropertiesJson);

public sealed record BoardGetInput
{
    public int? Id { get; init; }
}

public sealed record BoardExportInput
{
    public int? BoardId { get; init; }
}

public sealed record BoardExportOutput(string Url, string Method, IReadOnlyDictionary<string, string> Headers, DateTime ExpiresAtUtc);

public sealed record BoardUpdateInput
{
    public int? BoardId { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    public BoardUpdateSettingsInput? Settings { get; init; }
}

public sealed record BoardReorderInput
{
    public int? BoardId { get; init; }
    public IReadOnlyList<BoardCardOrder?>? Columns { get; init; }
}

public sealed record BoardDeleteInput
{
    public int? BoardId { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BoardUpdateSettingsInput
{
    public bool? SlickCohesionModeEnabled { get; init; }
    public bool? CardAttachmentThumbnailsEnabled { get; init; }
}

public sealed record BoardCreateInput
{
    private string? _description;
    private bool _descriptionSpecified;
    private int? _sourceBoardId;
    private bool _sourceBoardIdSpecified;
    private long? _byteLength;

    public string? Mode { get; init; } = "normal";
    public string? Name { get; init; }
    public string? Description
    {
        get => _description;
        init
        {
            _description = value;
            _descriptionSpecified = true;
        }
    }
    public int? SourceBoardId
    {
        get => _sourceBoardId;
        init
        {
            _sourceBoardId = value;
            _sourceBoardIdSpecified = true;
        }
    }

    public long? ByteLength
    {
        get => _byteLength;
        init
        {
            _byteLength = value;
            ByteLengthSpecified = true;
        }
    }

    [JsonIgnore]
    public bool ByteLengthSpecified { get; private set; }

    [JsonIgnore]
    public bool DescriptionSpecified => _descriptionSpecified;

    [JsonIgnore]
    public bool SourceBoardIdSpecified => _sourceBoardIdSpecified;
}

public sealed record BoardMutationReceipt(int Id, string Outcome);

public sealed record BoardImportUploadOutput(string Url, string Method, IReadOnlyDictionary<string, string> Headers,
    long ByteLength, DateTime ExpiresAtUtc);

public sealed record BoardListInput;

public sealed record BoardListOutput(
    IReadOnlyList<McpBoardSummary> Boards);

public sealed record IdentityGetInput;

public sealed record SystemInfoGetInput;

public sealed record ErrorLogGetInput
{
    public int? Id { get; init; }
}

public sealed record JobGetInput
{
    public int? Id { get; init; }
}

public sealed record IdentityGetOutput(
    McpIdentityUser User,
    McpAuthenticationContext Authentication);

public sealed record McpIdentityUser(
    int Id,
    string UserName,
    string DisplayName,
    string Role);

public sealed record McpAuthenticationContext(
    string Type,
    IReadOnlyList<string> Scopes);

public sealed record CardGetInput
{
    public int? BoardId { get; init; }
    public int? Id { get; init; }
    public bool Archived { get; init; }
}

public sealed record CardOptionsGetInput
{
    public int? Id { get; init; }
}

public sealed record ColumnsSetInput
{
    public int? BoardId { get; init; }
    public IReadOnlyList<ColumnEditEntry?>? Columns { get; init; }
}

public sealed record ColumnsSetOutput(int BoardId, IReadOnlyList<McpCardOptionColumn> Columns, string Outcome);

public sealed record CardAttachmentDeleteInput
{
    public int? BoardId { get; init; }
    public int? CardId { get; init; }
    public int? Id { get; init; }
}

public sealed record CardAttachmentDeleteOutput(int Id, string Outcome);

public sealed record CardAttachmentDownloadInput
{
    public int? BoardId { get; init; }
    public int? Id { get; init; }
}

public sealed record CardAttachmentDownloadOutput(string Url, string Method, IReadOnlyDictionary<string, string> Headers, DateTime ExpiresAtUtc);

public sealed record CardAttachmentUploadInput
{
    public int? BoardId { get; init; }
    public int? CardId { get; init; }
    public string FileName { get; init; } = string.Empty;
    public string? ContentType { get; init; }
    public long? ByteLength { get; init; }
}

public sealed record CardAttachmentUploadOutput(string Url, string Method, IReadOnlyDictionary<string, string> Headers,
    long ByteLength, string MarkdownSnippet, DateTime ExpiresAtUtc);

public sealed record CardOptionsGetOutput(
    int Id,
    IReadOnlyList<McpCardOptionColumn> Columns,
    IReadOnlyList<McpCardOptionMember> Members,
    IReadOnlyList<McpCardTypeSnapshot> CardTypes,
    int DefaultCardTypeId,
    IReadOnlyList<McpCardOptionTag> Tags,
    IReadOnlyList<McpCardOptionSlick> Slicks);

public sealed record McpCardOptionColumn(
    int Id,
    string Title);

public sealed record McpCardOptionMember(
    int UserId,
    string UserName,
    string DisplayName,
    string Role);

public sealed record McpCardTypeSnapshot(
    int Id,
    string Name,
    string? Emoji,
    McpStyle Style,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record CardTypeCreateInput
{
    private string? _emoji;

    public int? BoardId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Emoji
    {
        get => _emoji;
        init
        {
            _emoji = value;
            EmojiSpecified = true;
        }
    }
    public McpStyle? Style { get; init; }

    [JsonIgnore]
    public bool EmojiSpecified { get; private init; }
}

public sealed record CardTypeUpdateInput
{
    private string? _emoji;

    public int? BoardId { get; init; }
    public int? Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Emoji
    {
        get => _emoji;
        init
        {
            _emoji = value;
            EmojiSpecified = true;
        }
    }
    public McpStyle? Style { get; init; }

    [JsonIgnore]
    public bool EmojiSpecified { get; private init; }
}

public sealed record CardTypeIdInput
{
    public int? BoardId { get; init; }
    public int? Id { get; init; }
}

public sealed record CardTypeMutationOutput(McpCardTypeSnapshot CardType, string Outcome);

public sealed record CardTypeMutationReceipt(int Id, string Outcome);

public sealed record McpCardOptionTag(
    int Id,
    string Name,
    string? Emoji,
    McpStyle Style);

public sealed record McpCardOptionSlick(
    int Id,
    string Name,
    McpStyle Style);

public sealed record CardCreateInput
{
    public int? BoardId { get; init; }
    public int? ColumnId { get; init; }
    public int? CardTypeId { get; init; }
    public int? AssignedUserId { get; init; }
    public string? SlickName { get; init; }
    public string? ExternalUrl { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public IReadOnlyList<string>? TagNames { get; init; }
}

public sealed record CardUpdateInput
{
    private CardChanges _changes;

    public int? BoardId { get; init; }
    public int? Id { get; init; }
    public int? ColumnId { get; init; }

    [JsonIgnore]
    public CardChanges Changes => _changes;

    public string? Title
    {
        get => Changes.Title.Value;
        init => _changes = _changes with { Title = new(value) };
    }

    public string? Description
    {
        get => Changes.Description.Value;
        init => _changes = _changes with { Description = new(value) };
    }

    public IReadOnlyList<string>? TagNames
    {
        get => Changes.TagNames.Value;
        init => _changes = _changes with { TagNames = new(value) };
    }

    public int? CardTypeId
    {
        get => Changes.CardTypeId.Value;
        init => _changes = _changes with { CardTypeId = new(value) };
    }

    public int? AssignedUserId
    {
        get => Changes.AssignedUserId.Value;
        init => _changes = _changes with { AssignedUserId = new(value) };
    }

    public string? SlickName
    {
        get => Changes.SlickName.Value;
        init => _changes = _changes with { SlickName = new(value) };
    }

    public string? ExternalUrl
    {
        get => Changes.ExternalUrl.Value;
        init => _changes = _changes with { ExternalUrl = new(value) };
    }
}

public sealed record CardSearchInput
{
    public int? BoardId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Query
    {
        get;
        init => field = value ?? throw new JsonException("query must be a string.");
    }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CardSearchFilter? Filter
    {
        get;
        init => field = value ?? throw new JsonException("filter must be an object.");
    }
    public int Offset { get; init; }
    public int Limit { get; init; } = 20;
    public bool Archived { get; init; }
}

public sealed record CardMoveInput
{
    public int? BoardId { get; init; }
    public int? Id { get; init; }
    public int? ColumnId { get; init; }
    public int? AfterId { get; init; }
}

public sealed record CardSelectionInput
{
    public int? BoardId { get; init; }
    public IReadOnlyList<int>? CardIds { get; init; }
}

public sealed record CardRestoreInput
{
    public int? BoardId { get; init; }
    public int? Id { get; init; }
}

public sealed record CardCommentCreateInput
{
    public int? BoardId { get; init; }
    public int? Id { get; init; }
    public string Text { get; init; } = string.Empty;
}

public sealed record CardCommentUpdateInput
{
    public int? BoardId { get; init; }
    public int? CardId { get; init; }
    public int? Id { get; init; }
    public string Text { get; init; } = string.Empty;
}

public sealed record CardCommentDeleteInput
{
    public int? BoardId { get; init; }
    public int? CardId { get; init; }
    public int? Id { get; init; }
}

public sealed record SlickCreateInput
{
    public int? BoardId { get; init; }
    public string Name { get; init; } = string.Empty;
    public McpStyle? Style { get; init; }
}

public sealed record SlickUpdateInput
{
    private string? _name;
    private McpStyle? _style;

    public int? BoardId { get; init; }
    public int? Id { get; init; }
    public string? Name
    {
        get => _name;
        init
        {
            _name = value;
            NameSpecified = true;
        }
    }
    public McpStyle? Style
    {
        get => _style;
        init
        {
            _style = value;
            StyleSpecified = true;
        }
    }

    [JsonIgnore]
    public bool NameSpecified { get; private init; }

    [JsonIgnore]
    public bool StyleSpecified { get; private init; }
}

public sealed record SlickDeleteInput
{
    public int? BoardId { get; init; }
    public int? Id { get; init; }
}

public sealed record McpSlickSnapshot(
    int Id,
    string Name,
    McpStyle Style,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record SlickMutationOutput(
    McpSlickSnapshot Slick,
    string Outcome);

public sealed record SlickDeleteOutput(
    string Outcome);

public sealed record TagCreateInput
{
    private string? _emoji;
    private McpStyle? _style;

    public int? BoardId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Emoji
    {
        get => _emoji;
        init
        {
            _emoji = value;
            EmojiSpecified = true;
        }
    }
    public McpStyle? Style
    {
        get => _style;
        init
        {
            _style = value;
            StyleSpecified = true;
        }
    }

    [JsonIgnore]
    public bool EmojiSpecified { get; private init; }

    [JsonIgnore]
    public bool StyleSpecified { get; private init; }
}

public sealed record TagUpdateInput
{
    private string? _name;
    private string? _emoji;
    private McpStyle? _style;

    public int? BoardId { get; init; }
    public string CurrentTagName { get; init; } = string.Empty;
    public string? Name
    {
        get => _name;
        init
        {
            _name = value;
            NameSpecified = true;
        }
    }
    public string? Emoji
    {
        get => _emoji;
        init
        {
            _emoji = value;
            EmojiSpecified = true;
        }
    }
    public McpStyle? Style
    {
        get => _style;
        init
        {
            _style = value;
            StyleSpecified = true;
        }
    }

    [JsonIgnore]
    public bool NameSpecified { get; private init; }

    [JsonIgnore]
    public bool EmojiSpecified { get; private init; }

    [JsonIgnore]
    public bool StyleSpecified { get; private init; }
}

public sealed record TagDeleteInput
{
    public int? BoardId { get; init; }
    public int? Id { get; init; }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "styleName")]
[JsonDerivedType(typeof(McpAutoStyle), "auto")]
[JsonDerivedType(typeof(McpPresetStyle), "presets")]
[JsonDerivedType(typeof(McpSolidStyle), "solid")]
[JsonDerivedType(typeof(McpGradientStyle), "gradient")]
public abstract record McpStyle;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record McpAutoStyle : McpStyle;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record McpPresetStyle : McpStyle
{
    public int? PresetIndex { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record McpSolidStyle : McpStyle
{
    public string? BackgroundColor { get; init; }
    public string? TextColorMode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextColor { get; init; }

    public string? BorderMode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BorderColor { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record McpGradientStyle : McpStyle
{
    public string? LeftColor { get; init; }
    public string? RightColor { get; init; }
    public string? TextColorMode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextColor { get; init; }

    public string? BorderMode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BorderColor { get; init; }
}

public sealed record McpTagSnapshot(
    int Id,
    string Name,
    string? Emoji,
    McpStyle Style,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record TagMutationOutput(
    McpTagSnapshot Tag,
    string Outcome);

public sealed record TagDeleteOutput(
    string Outcome);

public sealed record CardMutationOutput(
    int Id,
    string Outcome);

public sealed record CardCommentMutationOutput(
    int Id,
    string Outcome);
