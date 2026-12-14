using Chat.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>A6: миграция частичного unique index для активной SessionId на реальном PostgreSQL.</summary>
public sealed class AgentSessionUniquenessMigrationTests
{
    [Fact]
    public async Task AgentSessionUniqueness_Should_DeduplicateAndRejectNewActiveConflict()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var options = new DbContextOptionsBuilder<ReadDbContext>()
            .UseNpgsql(database.ConnectionString, npgsql => npgsql.MigrationsAssembly("Chat.Storage").EnableRetryOnFailure())
            .ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;
        await using var context = new ReadDbContext(options);
        await context.GetService<IMigrator>().MigrateAsync("20261207160000_GrantExpiry");

        var oldId = Guid.NewGuid();
        var currentId = Guid.NewGuid();
        var compositeId = Guid.NewGuid();
        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await Insert(connection, oldId, "Chat", "@OLD", 1);
            await Insert(connection, currentId, "XDiary", "@NEW", 2);
            // Самая свежая запись — составная: она НЕ должна пережить миграцию.
            await Insert(connection, compositeId, "XDiary", "@DO@DigiTFactory", 3);
        }

        await context.GetService<IMigrator>().MigrateAsync();

        await using var verify = new NpgsqlConnection(database.ConnectionString);
        await verify.OpenAsync();
        await using (var query = new NpgsqlCommand("""
            SELECT "Id", "State", "SessionId" FROM "ReadModel"."agents" ORDER BY "RegisteredAt" NULLS LAST, "Id"
            """, verify))
        {
            await using var reader = await query.ExecuteReaderAsync();
            var rows = new List<(Guid Id, string State, string? SessionId)>();
            while (await reader.ReadAsync())
                rows.Add((reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            Assert.Contains(rows, row => row.Id == oldId && row.State == "Unbound" && row.SessionId is null);
            Assert.Contains(rows, row => row.Id == currentId && row.State == "Bound" && row.SessionId == "shared-session");
            Assert.Contains(rows, row => row.Id == compositeId && row.State == "Unbound" && row.SessionId is null);
        }

        await Assert.ThrowsAsync<PostgresException>(() => Insert(verify, Guid.NewGuid(), "Chat", "@RACE", 3));
    }

    private static Task<int> Insert(NpgsqlConnection connection, Guid id, string product, string role, long registeredAt)
    {
        var command = new NpgsqlCommand("""
            INSERT INTO "ReadModel"."agents" ("Id", "Product", "Role", "SessionId", "RegisteredAt", "State", "Version")
            VALUES (@id, @product, @role, 'shared-session', @registeredAt, 'Bound', 1)
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("product", product);
        command.Parameters.AddWithValue("role", role);
        command.Parameters.AddWithValue("registeredAt", registeredAt);
        return command.ExecuteNonQueryAsync();
    }
}
