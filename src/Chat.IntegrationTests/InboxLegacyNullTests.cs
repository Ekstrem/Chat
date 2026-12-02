using System.Net;
using System.Net.Http.Json;
using Chat.InternalContracts.Views;
using Chat.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>Регрессия D-01: исторические NULL Product не должны ронять inbox без фильтра.</summary>
public sealed class InboxLegacyNullTests
{
    [Fact]
    public async Task Inbox_When_LegacyProductIsNull_Should_Return200AndEmptyProduct()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReadDbContext>();
        var messageId = Guid.NewGuid();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO ""ReadModel"".""inbox""
                (""Id"", ""Product"", ""Role"", ""MessageId"", ""From"", ""Text"", ""Timestamp"")
            VALUES
                ({Guid.NewGuid()}, NULL, {"@BE"}, {messageId}, {"@LM"}, {"legacy-null-product"}, {timestamp});");

        using var client = factory.CreateClient();
        var response = await client.GetAsync("/messages/inbox?role=%40BE&product=Chat");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = await response.Content.ReadFromJsonAsync<InboxView>();
        var item = Assert.Single(view!.Messages);
        Assert.Equal(messageId, item.MessageId);
        Assert.Equal(string.Empty, item.Product);

        var filtered = await client.GetFromJsonAsync<InboxView>(
            "/messages/inbox?role=%40BE&product=XDiary");
        var legacy = Assert.Single(filtered!.Messages);
        Assert.Equal(messageId, legacy.MessageId);
        Assert.Equal(string.Empty, legacy.Product);
    }

    [Fact]
    public async Task InboxProductMigration_When_LegacyRowExists_Should_BackfillChat()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var dataSource = new NpgsqlDataSourceBuilder(database.ConnectionString)
            .EnableDynamicJson()
            .Build();
        var options = new DbContextOptionsBuilder<ReadDbContext>()
            .UseNpgsql(dataSource, npgsql => npgsql.MigrationsAssembly("Chat.Storage"))
            .ConfigureWarnings(warnings => warnings.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;
        await using var db = new ReadDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync("20261201000000_InboxProduct");
        var messageId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO ""ReadModel"".""inbox""
                (""Id"", ""Product"", ""Role"", ""MessageId"", ""From"", ""Text"", ""Timestamp"")
            VALUES
                ({Guid.NewGuid()}, NULL, {"@BE"}, {messageId}, {"@LM"}, {"legacy-null-product"}, {1L});");

        await db.Database.MigrateAsync();

        var product = await db.Inbox.Where(row => row.MessageId == messageId)
            .Select(row => row.Product)
            .SingleAsync();
        Assert.Equal("Chat", product);
    }
}
