using System.Net;
using System.Net.Http.Json;
using Chat.InternalContracts.Views;
using Chat.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
        var response = await client.GetAsync("/messages/inbox?role=%40BE");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = await response.Content.ReadFromJsonAsync<InboxView>();
        var item = Assert.Single(view!.Messages);
        Assert.Equal(messageId, item.MessageId);
        Assert.Equal(string.Empty, item.Product);

        var filtered = await client.GetFromJsonAsync<InboxView>(
            "/messages/inbox?role=%40BE&product=Chat");
        Assert.Empty(filtered!.Messages);
    }
}
