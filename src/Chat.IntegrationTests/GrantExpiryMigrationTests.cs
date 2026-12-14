using System.Text.Json;
using Chat.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>AC3: legacy agent_access получает конечный expiresAt при реальной миграции.</summary>
public sealed class GrantExpiryMigrationTests
{
    [Fact]
    public async Task GrantExpiry_When_LegacyJsonb_Should_BackfillFiniteExpiry()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var options = new DbContextOptionsBuilder<ReadDbContext>()
            .UseNpgsql(database.ConnectionString, npgsql => npgsql.MigrationsAssembly("Chat.Storage").EnableRetryOnFailure())
            .ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;
        await using var context = new ReadDbContext(options);
        await context.GetService<IMigrator>().MigrateAsync("20261203150000_AuthorizationReadModels");

        var id = Guid.NewGuid();
        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var insert = new NpgsqlCommand("""
                INSERT INTO "ReadModel"."agent_access"
                    ("Id", "Product", "Role", "WriteTargets", "ReadTargets", "Delegations", "Managers", "Version")
                VALUES (@id, 'Chat', '@BE', @write::jsonb, @read::jsonb, '[]'::jsonb, '[]'::jsonb, 1)
                """, connection);
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("write", """[{"Target":"XDiary","GrantedAt":1,"RevokedAt":null,"Throttle":null}]""");
            insert.Parameters.AddWithValue("read", """[{"Target":"XDiary","GrantedAt":1,"RevokedAt":null,"Throttle":null}]""");
            await insert.ExecuteNonQueryAsync();
        }

        await context.GetService<IMigrator>().MigrateAsync();

        await using var verify = new NpgsqlConnection(database.ConnectionString);
        await verify.OpenAsync();
        await using var query = new NpgsqlCommand(
            "SELECT \"WriteTargets\"::text, \"ReadTargets\"::text FROM \"ReadModel\".\"agent_access\" WHERE \"Id\"=@id", verify);
        query.Parameters.AddWithValue("id", id);
        await using var reader = await query.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        foreach (var index in new[] { 0, 1 })
        {
            var target = JsonDocument.Parse(reader.GetString(index)).RootElement[0];
            Assert.Equal(1796774399000, target.GetProperty("expiresAt").GetInt64());
        }
    }
}
