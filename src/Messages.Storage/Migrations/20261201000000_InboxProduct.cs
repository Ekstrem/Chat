using Messages.Storage;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Messages.Storage.Migrations;

/// <summary>
/// inbox MV: колонка Product (корень идентичности агрегата) и индекс по ней.
/// Нужна для кросс-проектной фильтрации inbox без JOIN с messages.
/// </summary>
[DbContext(typeof(ReadDbContext))]
[Migration("20261201000000_InboxProduct")]
public partial class InboxProduct : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS "ReadModel"."inbox"
                ADD COLUMN IF NOT EXISTS "Product" character varying(64) NULL;
            """);

        migrationBuilder.Sql("""
            CREATE INDEX IF NOT EXISTS "IX_inbox_Product"
                ON "ReadModel"."inbox" ("Product");
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS "ReadModel"."IX_inbox_Product";
            """);

        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS "ReadModel"."inbox"
                DROP COLUMN IF EXISTS "Product";
            """);
    }
}