using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Chat.Storage.Migrations;

/// <summary>A6: активная SessionId принадлежит не более чем одной паре (product, role).</summary>
[Migration("20261211130000_AgentSessionUniqueness")]
[DbContext(typeof(ReadDbContext))]
public sealed class AgentSessionUniqueness : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""
            WITH ranked AS (
                SELECT "Id", ROW_NUMBER() OVER (
                    PARTITION BY "SessionId" ORDER BY
                        CASE WHEN "Role" ~ '^@[A-Za-z][A-Za-z0-9_]*$' THEN 0 ELSE 1 END,
                        "RegisteredAt" DESC NULLS LAST, "Id" DESC
                ) AS position
                FROM "ReadModel"."agents"
                WHERE "SessionId" IS NOT NULL AND "State" = 'Bound'
            )
            UPDATE "ReadModel"."agents" AS agent
            SET "SessionId" = NULL, "RegisteredAt" = NULL, "State" = 'Unbound'
            FROM ranked
            WHERE agent."Id" = ranked."Id" AND ranked.position > 1;

            CREATE UNIQUE INDEX IF NOT EXISTS "IX_agents_ActiveSessionId"
                ON "ReadModel"."agents" ("SessionId")
                WHERE "SessionId" IS NOT NULL AND "State" = 'Bound';
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""
            DROP INDEX IF EXISTS "ReadModel"."IX_agents_ActiveSessionId";
            """);
}
