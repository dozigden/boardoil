using BoardOil.Data.Abstractions.Entities;
using BoardOil.Ef;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BoardOil.Api.Tests;

public sealed class McpCardPreviewPreferenceMigrationIntegrationTests
{
    [Fact]
    public async Task McpCardPreviewPreference_ShouldDefaultExistingAndNewAccountsToEnabled()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<BoardOilDbContext>().UseSqlite(connection).Options;
        var createdAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        await using (var db = new BoardOilDbContext(options))
        {
            await db.Database.MigrateAsync("20261121074812_AnnounceSlickEffects");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Users" ("UserName", "DisplayName", "Email", "Role", "IdentityType", "IsActive", "CreatedAtUtc", "UpdatedAtUtc")
                VALUES ({"existing"}, {"Existing User"}, {"existing@example.test"}, 0, 0, 1, {createdAt}, {createdAt});
                """);
        }

        await using var migrated = new BoardOilDbContext(options);
        await migrated.Database.MigrateAsync();
        var existing = await migrated.Users.SingleAsync();
        Assert.False(existing.McpCardPreviewsDisabled);

        var newUser = new EntityUser { UserName = "new", DisplayName = "New User", Email = "new@example.test" };
        migrated.Users.Add(newUser);
        await migrated.SaveChangesAsync();
        await migrated.Entry(newUser).ReloadAsync();
        Assert.False(newUser.McpCardPreviewsDisabled);
    }
}
