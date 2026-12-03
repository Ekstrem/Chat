using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Chat.Storage.Migrations;

/// <summary>Read models BC-Agents и BC-Access-Control.</summary>
[Migration("20261203150000_AuthorizationReadModels")]
[DbContext(typeof(ReadDbContext))]
public sealed class AuthorizationReadModels : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS "ReadModel"."agents" (
                "Id" uuid NOT NULL,
                "Product" character varying(64) NOT NULL,
                "Role" character varying(64) NOT NULL,
                "SessionId" text NULL,
                "RegisteredAt" bigint NULL,
                "State" character varying(16) NOT NULL,
                "Version" bigint NOT NULL,
                CONSTRAINT "PK_agents" PRIMARY KEY ("Id")
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_agents_Product_Role"
                ON "ReadModel"."agents" ("Product", "Role");
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("DROP TABLE IF EXISTS \"ReadModel\".\"agents\";");
}
