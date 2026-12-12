using BoardOil.Contracts.Card;

namespace BoardOil.Contracts.Board;

public sealed record BoardSummaryDto(
    int Id,
    string Name,
    string Description,
    bool SlickCohesionModeEnabled,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    string? CurrentUserRole,
    bool CardAttachmentThumbnailsEnabled = true);

public sealed record SystemBoardSummaryDto(
    int Id,
    string Name,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc);

public sealed record DeletedBoardSummaryDto(
    int Id,
    string Name,
    DateTime DeletedAtUtc);

public sealed record BoardDto(
    int Id,
    string Name,
    string Description,
    bool SlickCohesionModeEnabled,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    string? CurrentUserRole,
    IReadOnlyList<BoardColumnDto> Columns,
    bool CardAttachmentThumbnailsEnabled = true);

public sealed record CreateBoardRequest(
    string Name,
    string? Description = null);

public sealed record CloneBoardRequest(
    string Name,
    string? Description = null);

public sealed record ImportBoardPackageRequest(
    string? Name,
    Stream PackageContent)
{
    public long? DeclaredByteLength { get; init; }

    public ImportBoardPackageRequest(string? name, byte[] packageContent)
        : this(name, new MemoryStream(packageContent, writable: false)) { }
}

public sealed record UpdateBoardRequest(
    string Name,
    bool SlickCohesionModeEnabled,
    string? Description = null,
    bool? CardAttachmentThumbnailsEnabled = null);

public sealed record BoardColumnDto(
    int Id,
    string Title,
    string SortKey,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    IReadOnlyList<CardDto> Cards);
