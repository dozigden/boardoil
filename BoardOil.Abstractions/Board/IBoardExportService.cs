using BoardOil.Contracts.Board;
using BoardOil.Contracts.Common;

namespace BoardOil.Abstractions.Board;

public interface IBoardExportService
{
    Task<ApiError?> CheckExportAccessAsync(int boardId, int actorUserId);

    Task<ApiResult<BoardPackageExportDto>> ExportBoardAsync(int boardId, int actorUserId, string exportedByVersion, CancellationToken cancellationToken = default);
}
