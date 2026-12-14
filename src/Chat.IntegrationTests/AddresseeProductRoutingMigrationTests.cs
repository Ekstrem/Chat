using Chat.InternalContracts;
using Chat.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>Addressee migration: legacy string JSON → (product,role), inbox source/target products.</summary>
public sealed class AddresseeProductRoutingMigrationTests
{
    [Fact]
    public async Task AddresseeMigration_When_LegacyJsonExists_Should_ConvertTargetsAndReceipts()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var dataSource = new NpgsqlDataSourceBuilder(database.ConnectionString)
            .EnableDynamicJson().Build();
        var options = new DbContextOptionsBuilder<ReadDbContext>()
            .UseNpgsql(dataSource, npgsql => npgsql.MigrationsAssembly("Chat.Storage").EnableRetryOnFailure())
            .ConfigureWarnings(warnings => warnings.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;
        await using var db = new ReadDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync("20261202120000_LastReadProduct");
        var messageId = Guid.NewGuid();
        var legacyTo = "[\"@DO\"]";
        var legacyReceipts = "[{\"addressee\":\"@DO\",\"moment\":123}]";
        var emptyArray = "[]";
        var emptyObject = "{}";
        await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO ""ReadModel"".""messages""
                (""Id"",""Product"",""Role"",""Timestamp"",""To"",""Text"",""Attachments"",""ReplyTo"",""ExtendedFields"",""ReadReceipts"",""Version"",""CreatedAt"",""UpdatedAt"")
            VALUES
                ({messageId},{"Chat"},{"@BE"},{1000L},{legacyTo}::jsonb,{"legacy"},{emptyArray}::jsonb,NULL,{emptyObject}::jsonb,{legacyReceipts}::jsonb,{1000L},{"now"},{"now"});
            INSERT INTO ""ReadModel"".""inbox""
                (""Id"",""Product"",""Role"",""MessageId"",""From"",""Text"",""Timestamp"")
            VALUES
                ({Guid.NewGuid()},NULL,{"@DO"},{messageId},{"@BE"},{"legacy"},{1000L});");

        await db.Database.MigrateAsync();

        var message = await db.Messages.AsNoTracking().SingleAsync(row => row.Id == messageId);
        var target = Assert.Single(message.To);
        Assert.Equal("Chat", target.Product);
        Assert.Equal("@DO", target.Role);
        var receipt = Assert.Single(message.ReadReceipts);
        Assert.Equal("Chat", receipt.Product);
        Assert.Equal("@DO", receipt.Role);
        var inbox = await db.Inbox.AsNoTracking().SingleAsync(row => row.MessageId == messageId);
        Assert.Equal("Chat", inbox.Product);
        Assert.Equal("Chat", inbox.SourceProduct);
    }
}
