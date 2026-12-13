using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Messages.Storage.Migrations;

/// <summary>Независимые курсоры last_read для пары (Product, Role).</summary>
[Migration("20261202120000_LastReadProduct")]
[DbContext(typeof(ReadDbContext))]
public sealed class LastReadProduct : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""
            ALTER TABLE IF EXISTS "ReadModel"."last_read"
                ADD COLUMN IF NOT EXISTS "Product" character varying(64) NULL;

            UPDATE "ReadModel"."last_read"
            SET "Product" = 'Chat'
            WHERE "Product" IS NULL;

            ALTER TABLE IF EXISTS "ReadModel"."last_read"
                ALTER COLUMN "Product" SET NOT NULL;

            CREATE UNIQUE INDEX IF NOT EXISTS "IX_last_read_Product_Role"
                ON "ReadModel"."last_read" ("Product", "Role");

            -- До второго продукта все существующие курсоры относились к Chat.
            -- Копия в global-режим сохраняет поведение HTTP-клиентов без product после upgrade.
            INSERT INTO "ReadModel"."last_read" ("Id", "Product", "Role", "LastReadAt")
            SELECT gen_random_uuid(), '', "Role", "LastReadAt"
            FROM "ReadModel"."last_read"
            WHERE "Product" = 'Chat';
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""
            DROP INDEX IF EXISTS "ReadModel"."IX_last_read_Product_Role";
            ALTER TABLE IF EXISTS "ReadModel"."last_read"
                DROP COLUMN IF EXISTS "Product";
            """);
}
