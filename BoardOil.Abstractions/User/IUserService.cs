using BoardOil.Contracts.Auth;
using BoardOil.Contracts.Common;
using BoardOil.Contracts.Users;

namespace BoardOil.Abstractions.Users;

public interface IUserService
{
    Task<ApiResult<IReadOnlyList<UserDirectoryEntryDto>>> GetUsersAsync();
    Task<ApiResult<AuthUserDto>> GetCurrentIdentityAsync(int actorUserId);
    Task<ApiResult> MarkAnnouncementReadAsync(int actorUserId);
    bool AreMcpCardPreviewsEnabled(int actorUserId);
    Task<ApiResult<OwnUserProfileDto>> GetOwnProfileAsync(int actorUserId);
    Task<ApiResult<OwnUserProfileDto>> UpdateOwnProfileAsync(int actorUserId, UpdateOwnUserProfileRequest request);
}
