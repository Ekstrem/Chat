using Chat.InternalContracts;
using Chat.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>Миграция last_read: сохранение Chat-курсора и global legacy-копии.</summary>
public sealed class LastReadProductMigrationTests
{
    [Fact]
    public async Task LastReadProductMigration_When_LegacyCursorExists_Should_PreserveAndCloneGlobal()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var dataSource = new NpgsqlDataSourceBuilder(database.ConnectionString)
            .EnableDynamicJson()
            .Build();
        var options = new DbContextOptionsBuilder<ReadDbContext>()
            .UseNpgsql(dataSource, npgsql => npgsql.MigrationsAssembly("Chat.Storage").EnableRetryOnFailure())
            .ConfigureWarnings(warnings => warnings.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;
        await using var db = new ReadDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync("20261201150000_BackfillInboxProduct");
        var legacyId = DeterministicId.For("last_read", "@BE");
        await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO ""ReadModel"".""last_read"" (""Id"", ""Role"", ""LastReadAt"")
            VALUES ({legacyId}, {"@BE"}, {123L});");

        await db.Database.MigrateAsync();

        var rows = await db.LastRead.ToListAsync();
        Assert.Equal(2, rows.Count);
        var chat = Assert.Single(rows, row => row.Product == "Chat");
        var global = Assert.Single(rows, row => row.Product == string.Empty);
        Assert.Equal(legacyId, chat.Id);
        Assert.Equal(123L, chat.LastReadAt);
        Assert.Equal(123L, global.LastReadAt);
        Assert.NotEqual(legacyId, global.Id);
    }
}
