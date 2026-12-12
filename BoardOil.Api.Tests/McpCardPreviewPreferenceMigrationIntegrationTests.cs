using BoardOil.Data.Abstractions.Entities;
using BoardOil.Ef;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BoardOil.Api.Tests;

public sealed class McpCardPreviewPreferenceMigrationIntegrationTests
{
    [Fact]
    public async Task RemoveMcpCardPreviewPreference_ShouldPreserveAccountDataAndUserIdSequence()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<BoardOilDbContext>().UseSqlite(connection).Options;
        await using var db = new BoardOilDbContext(options);
        await db.Database.MigrateAsync("20261206185439_AddMcpCardPreviewsDisabled");
        var user = new EntityUser
        {
            UserName = "existing", DisplayName = "Existing User", Email = "existing@example.test",
            ExperimentalFeaturesEnabled = true
        };
        db.Add(new EntityBoardMember { User = user, Board = new EntityBoard { Name = "Existing board" } });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Users" SET "McpCardPreviewsDisabled" = 1 WHERE "Id" = {user.Id};
            """);

        var deletedUser = new EntityUser { UserName = "deleted", DisplayName = "Deleted User", Email = "deleted@example.test" };
        db.Users.Add(deletedUser);
        await db.SaveChangesAsync();
        var highestIssuedId = deletedUser.Id;
        db.Users.Remove(deletedUser);
        await db.SaveChangesAsync();

        await db.Database.MigrateAsync();

        var newUser = new EntityUser { UserName = "new", DisplayName = "New User", Email = "new@example.test" };
        db.Users.Add(newUser);
        await db.SaveChangesAsync();

        Assert.True(newUser.Id > highestIssuedId, $"User ID {newUser.Id} must exceed the previously issued ID {highestIssuedId}.");
        var existing = await db.Users.AsNoTracking().Include(account => account.BoardMemberships).SingleAsync(account => account.Id == user.Id);
        Assert.Equal(user.Id, existing.Id);
        Assert.Equal(user.Email, existing.Email);
        Assert.True(existing.ExperimentalFeaturesEnabled);
        Assert.Single(existing.BoardMemberships);
        var columns = await db.Database.SqlQueryRaw<string>("""
            SELECT "name" AS "Value" FROM pragma_table_info('Users')
            """).ToListAsync();
        Assert.DoesNotContain("McpCardPreviewsDisabled", columns);
    }
}
