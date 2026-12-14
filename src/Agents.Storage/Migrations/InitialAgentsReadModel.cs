using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Agents.Storage.Migrations;

/// <summary>Read Store Agents: MV agents, reservation активных SessionId, partial unique index.</summary>
[DbContext(typeof(AgentsDbContext))]
[Migration("20261213000000_InitialAgentsReadModel")]
public sealed class InitialAgentsReadModel : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""
            CREATE SCHEMA IF NOT EXISTS "ReadModel";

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
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_agents_ActiveSessionId"
                ON "ReadModel"."agents" ("SessionId")
                WHERE "SessionId" IS NOT NULL AND "State" = 'Bound';

            CREATE TABLE IF NOT EXISTS "ReadModel"."agent_session_reservations" (
                "Product" character varying(64) NOT NULL,
                "Role" character varying(64) NOT NULL,
                "SessionId" text NOT NULL,
                "RegisteredAt" bigint NOT NULL,
                CONSTRAINT "PK_agent_session_reservations" PRIMARY KEY ("Product", "Role")
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_agent_session_reservations_SessionId"
                ON "ReadModel"."agent_session_reservations" ("SessionId");
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""
            DROP TABLE IF EXISTS "ReadModel"."agent_session_reservations";
            DROP TABLE IF EXISTS "ReadModel"."agents";
            """);
}
