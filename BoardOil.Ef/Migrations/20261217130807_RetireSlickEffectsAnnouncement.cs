using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BoardOil.Ef.Migrations;

[DbContext(typeof(BoardOilDbContext))]
[Migration("20261217130807_RetireSlickEffectsAnnouncement")]
public sealed class RetireSlickEffectsAnnouncement : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Retiring a release announcement should preserve the account's last edit time.
        migrationBuilder.Sql("""
            UPDATE "Users"
            SET "HasUnreadAnnouncement" = 0
            WHERE "HasUnreadAnnouncement" = 1;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The previous unread flags cannot be reconstructed.
    }
}
