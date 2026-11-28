using BoardOil.Abstractions.Board;
using BoardOil.Contracts.Board;
using BoardOil.Data.Abstractions.Entities;
using BoardOil.Services.Tests.Infrastructure;
using Xunit;

namespace BoardOil.Services.Tests;

public sealed class SystemBoardServiceTests : TestBaseDb
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public async Task AddMemberAsync_WhenUserDoesNotExist_ShouldReturnUserFieldError(int userId)
    {
        // Arrange
        var board = CreateBoard("User validation").Build();
        var service = ResolveService<ISystemBoardService>();

        // Act
        var result = await service.AddMemberAsync(board.BoardId, new AddBoardMemberRequest(userId, "Contributor"));

        // Assert
        Assert.False(result.Success);
        Assert.Equal(400, result.StatusCode);
        Assert.Equal(["Select an active user."], result.ValidationErrors!["userId"]);
    }

    [Fact]
    public async Task AddMemberAsync_WhenUserIsInactive_ShouldReturnUserFieldError()
    {
        // Arrange
        var board = CreateBoard("Inactive user validation").Build();
        var userId = await CreateUserAsync("inactive-member", UserRole.Standard, isActive: false);
        var service = ResolveService<ISystemBoardService>();

        // Act
        var result = await service.AddMemberAsync(board.BoardId, new AddBoardMemberRequest(userId, "Contributor"));

        // Assert
        Assert.False(result.Success);
        Assert.Equal(400, result.StatusCode);
        Assert.Equal(["Select an active user."], result.ValidationErrors!["userId"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Admin")]
    public async Task AddMemberAsync_WhenRoleIsInvalid_ShouldReturnRoleFieldError(string role)
    {
        // Arrange
        var board = CreateBoard("Role validation").Build();
        var service = ResolveService<ISystemBoardService>();

        // Act
        var result = await service.AddMemberAsync(board.BoardId, new AddBoardMemberRequest(ActorUserId, role));

        // Assert
        Assert.False(result.Success);
        Assert.Equal(400, result.StatusCode);
        Assert.Equal(["Role must be 'Owner' or 'Contributor'."], result.ValidationErrors!["role"]);
    }

    [Fact]
    public async Task GetBoardsAsync_ShouldReturnAllBoards()
    {
        // Arrange
        CreateBoard("Actor Board").Build();
        await CreateForeignBoardAsync("Foreign Board");
        var service = CreateService();

        // Act
        var result = await service.GetBoardsAsync();

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Contains(result.Data!, x => x.Name == "Actor Board");
        Assert.Contains(result.Data!, x => x.Name == "Foreign Board");
    }

    [Fact]
    public async Task GetMembersAsync_ShouldIncludeProfileImagesWhenAvailable()
    {
        // Arrange
        var (boardId, ownerUserId) = await CreateForeignBoardAsync("Profile Images Board");
        var memberUserId = await CreateUserAsync("member", UserRole.Standard);
        DbContextForArrange.BoardMembers.Add(new EntityBoardMember
        {
            BoardId = boardId,
            UserId = memberUserId,
            Role = BoardMemberRole.Contributor,
        });
        var imagePath = await AddProfileImageAsync(ownerUserId);
        var service = CreateService();

        // Act
        var result = await service.GetMembersAsync(boardId);

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(imagePath, Assert.Single(result.Data, member => member.UserId == ownerUserId).ProfileImageRelativePath);
        Assert.Null(Assert.Single(result.Data, member => member.UserId == memberUserId).ProfileImageRelativePath);
    }

    [Fact]
    public async Task RestoreBoardAsync_WhenAlreadyActive_ShouldReturnBoardWithoutChangingTimestamps()
    {
        var board = CreateBoard().Build();
        var original = DbContextForArrange.Boards.Single(x => x.Id == board.BoardId);

        var result = await CreateService().RestoreBoardAsync(board.BoardId);

        Assert.True(result.Success, result.Message);
        Assert.Equal(original.UpdatedAtUtc, result.Data!.UpdatedAtUtc);
    }

    [Theory]
    [InlineData(true, 409)]
    [InlineData(false, 404)]
    public async Task QueueBoardPurgeAsync_WhenBoardIsActiveOrMissing_ShouldRejectIt(bool exists, int statusCode)
    {
        var boardId = exists ? CreateBoard().Build().BoardId : int.MaxValue;

        var result = await CreateService().QueueBoardPurgeAsync(boardId, ActorUserId, TestContext.Current.CancellationToken);

        Assert.Equal(statusCode, result.StatusCode);
        Assert.Empty(DbContextForAssert.Jobs);
    }

    [Fact]
    public async Task AddMemberAsync_WhenActorIsNotBoardMember_ShouldStillAddMembership()
    {
        // Arrange
        var (boardId, _) = await CreateForeignBoardAsync("Backstop Board");
        var targetUserId = await CreateUserAsync("member-target", UserRole.Standard);
        var imagePath = await AddProfileImageAsync(targetUserId);
        var service = CreateService();

        // Act
        var result = await service.AddMemberAsync(boardId, new AddBoardMemberRequest(targetUserId, "Contributor"));

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(201, result.StatusCode);
        Assert.Equal(targetUserId, result.Data!.UserId);
        Assert.Equal("Contributor", result.Data.Role);
        Assert.Equal(imagePath, result.Data.ProfileImageRelativePath);
    }

    [Fact]
    public async Task UpdateMemberRoleAsync_ShouldIncludeProfileImage()
    {
        // Arrange
        var (boardId, _) = await CreateForeignBoardAsync("Member Role Board");
        var memberUserId = await CreateUserAsync("member", UserRole.Standard);
        DbContextForArrange.BoardMembers.Add(new EntityBoardMember
        {
            BoardId = boardId,
            UserId = memberUserId,
            Role = BoardMemberRole.Contributor,
        });
        var imagePath = await AddProfileImageAsync(memberUserId);
        var service = CreateService();

        // Act
        var result = await service.UpdateMemberRoleAsync(boardId, memberUserId, new UpdateBoardMemberRoleRequest("Owner"));

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal("Owner", result.Data.Role);
        Assert.Equal(imagePath, result.Data.ProfileImageRelativePath);
    }

    [Fact]
    public async Task UpdateMemberRoleAsync_WhenDemotingLastOwner_ShouldReturnBadRequest()
    {
        // Arrange
        var (boardId, ownerUserId) = await CreateForeignBoardAsync("Owner Guard Board");
        var service = CreateService();

        // Act
        var result = await service.UpdateMemberRoleAsync(boardId, ownerUserId, new UpdateBoardMemberRoleRequest("Contributor"));

        // Assert
        Assert.False(result.Success);
        Assert.Equal(400, result.StatusCode);
        Assert.Equal("Board must have at least one owner.", result.Message);
    }

    [Fact]
    public async Task AddMemberAsync_WhenUserAlreadyMember_ShouldReturnBadRequest()
    {
        // Arrange
        var (boardId, _) = await CreateForeignBoardAsync("Duplicate Member Board");
        var userId = await CreateUserAsync("duplicate-user", UserRole.Standard);
        var service = CreateService();

        var added = await service.AddMemberAsync(boardId, new AddBoardMemberRequest(userId, "Contributor"));
        Assert.True(added.Success);

        // Act
        var result = await service.AddMemberAsync(boardId, new AddBoardMemberRequest(userId, "Owner"));

        // Assert
        Assert.False(result.Success);
        Assert.Equal(400, result.StatusCode);
        Assert.Equal(["User is already a board member."], result.ValidationErrors!["userId"]);
    }

    private ISystemBoardService CreateService()
    {
        return ResolveService<ISystemBoardService>();
    }

    private async Task<string> AddProfileImageAsync(int userId)
    {
        var image = new EntityImage
        {
            EntityType = ImageEntityType.UserProfile,
            EntityId = userId,
            OriginalFileName = "avatar.png",
            ContentType = "image/png",
            RelativePath = $"userprofile/{userId}/avatar.png",
            ByteLength = 1024,
            Width = 256,
            Height = 256,
        };
        DbContextForArrange.Images.Add(image);
        await DbContextForArrange.SaveChangesAsync();
        return image.RelativePath;
    }

    private async Task<int> CreateUserAsync(string userNamePrefix, UserRole role, bool isActive = true)
    {
        var now = DateTime.UtcNow;
        var userName = $"{userNamePrefix}-{Guid.NewGuid():N}";
        var email = $"{userName}@localhost";
        var user = new EntityUser
        {
            UserName = userName,
            Email = email,
            PasswordHash = "test-hash",
            Role = role,
            IsActive = isActive,
        };
        DbContextForArrange.Users.Add(user);
        await DbContextForArrange.SaveChangesAsync();
        return user.Id;
    }

    private async Task<(int BoardId, int OwnerUserId)> CreateForeignBoardAsync(string boardName)
    {
        var now = DateTime.UtcNow;
        var ownerUserId = await CreateUserAsync("board-owner", UserRole.Standard);

        var board = new EntityBoard
        {
            Name = boardName,
        };
        board.Members.Add(new EntityBoardMember
        {
            UserId = ownerUserId,
            Role = BoardMemberRole.Owner,
        });
        DbContextForArrange.Boards.Add(board);
        await DbContextForArrange.SaveChangesAsync();
        return (board.Id, ownerUserId);
    }
}
