using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace AccessControl.Storage.Migrations;

/// <summary>AC3: срок обязателен; legacy-гранты получают явный срок до 2026-12-08T23:59:59Z.</summary>
[Migration("20261207160000_GrantExpiry")]
[DbContext(typeof(AccessDbContext))]
public sealed class GrantExpiry : Migration
{
    private const long LegacyExpiresAt = 1796774399000;

    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql($"""
            UPDATE "ReadModel"."agent_access"
            SET "WriteTargets" = (
                SELECT COALESCE(jsonb_agg(CASE WHEN item ? 'expiresAt' THEN item
                    ELSE item || jsonb_build_object('expiresAt', {LegacyExpiresAt}) END), '[]'::jsonb)
                FROM jsonb_array_elements("WriteTargets") item),
                "ReadTargets" = (
                SELECT COALESCE(jsonb_agg(CASE WHEN item ? 'expiresAt' THEN item
                    ELSE item || jsonb_build_object('expiresAt', {LegacyExpiresAt}) END), '[]'::jsonb)
                FROM jsonb_array_elements("ReadTargets") item);
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""
            UPDATE "ReadModel"."agent_access"
            SET "WriteTargets" = COALESCE((SELECT jsonb_agg(item - 'expiresAt')
                FROM jsonb_array_elements("WriteTargets") item), '[]'::jsonb),
                "ReadTargets" = COALESCE((SELECT jsonb_agg(item - 'expiresAt')
                FROM jsonb_array_elements("ReadTargets") item), '[]'::jsonb);
            """);
}
