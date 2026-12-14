using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Messages.Storage.Migrations;

/// <summary>Миграция Addressee=(product,role) для существующих проекций.</summary>
[Migration("20261202153000_AddresseeProductRouting")]
[DbContext(typeof(ReadDbContext))]
public sealed class AddresseeProductRouting : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS "ReadModel"."inbox"
                ADD COLUMN IF NOT EXISTS "SourceProduct" character varying(64) NULL;

            UPDATE "ReadModel"."inbox" AS i
            SET "SourceProduct" = m."Product"
            FROM "ReadModel"."messages" AS m
            WHERE i."MessageId" = m."Id";

            UPDATE "ReadModel"."inbox" AS i
            SET "Product" = m."Product"
            FROM "ReadModel"."messages" AS m
            WHERE i."MessageId" = m."Id"
              AND (i."Product" IS NULL OR i."Product" = '');

            UPDATE "ReadModel"."messages" AS m
            SET "To" = (
                SELECT jsonb_agg(jsonb_build_object('Product', m."Product", 'Role', addr.value))
                FROM jsonb_array_elements_text(m."To") AS addr(value)
            )
            WHERE jsonb_typeof(m."To"->0) = 'string';

            UPDATE "ReadModel"."messages" AS m
            SET "ReadReceipts" = (
                SELECT jsonb_agg(jsonb_build_object(
                    'Product', m."Product",
                    'Role', item.value->>'addressee',
                    'Moment', (item.value->>'moment')::bigint))
                FROM jsonb_array_elements(m."ReadReceipts") AS item(value)
            )
            WHERE jsonb_typeof(m."ReadReceipts"->0) = 'object'
              AND m."ReadReceipts"->0 ? 'addressee';

            CREATE INDEX IF NOT EXISTS "IX_inbox_Product_Role_MessageId"
                ON "ReadModel"."inbox" ("Product", "Role", "MessageId");
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Обратное преобразование теряет addressee.product; намеренно не выполняется.
    }
}
