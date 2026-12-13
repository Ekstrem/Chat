using Messages.Storage;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Messages.Storage.Migrations;

/// <summary>
/// D1: колонки JSON-проекций → jsonb, чтобы EF + Npgsql могли транслировать
/// .Contains / .Any в оператор @> (JSONB containment).
/// </summary>
[DbContext(typeof(ReadDbContext))]
[Migration("20261201000001_JsonColumnsToJsonb")]
public partial class JsonColumnsToJsonb : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // messages
        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS "ReadModel"."messages"
                ALTER COLUMN "To"          TYPE jsonb USING "To"::jsonb,
                ALTER COLUMN "Attachments" TYPE jsonb USING "Attachments"::jsonb,
                ALTER COLUMN "ExtendedFields" TYPE jsonb USING "ExtendedFields"::jsonb,
                ALTER COLUMN "ReadReceipts"   TYPE jsonb USING "ReadReceipts"::jsonb;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS "ReadModel"."messages"
                ALTER COLUMN "To"          TYPE text USING "To"::text,
                ALTER COLUMN "Attachments" TYPE text USING "Attachments"::text,
                ALTER COLUMN "ExtendedFields" TYPE text USING "ExtendedFields"::text,
                ALTER COLUMN "ReadReceipts"   TYPE text USING "ReadReceipts"::text;
            """);
    }
}