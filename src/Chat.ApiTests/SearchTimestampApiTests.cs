using System.Net.Http.Json;
using Chat.InternalContracts.Views;
using Xunit;

namespace Chat.ApiTests;

/// <summary>R-6: поиск по точной метке времени.</summary>
public sealed class SearchTimestampApiTests : IClassFixture<ChatApiFactory>
{
    private readonly ChatApiFactory _factory;

    public SearchTimestampApiTests(ChatApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Search_When_TimestampExact_Should_ReturnOnlyMatchingMessage()
    {
        using var client = _factory.CreateClient();
        var marker = $"timestamp-{Guid.NewGuid():N}";
        await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(),
            product = "Chat",
            role = "@BE",
            to = "@DO",
            text = marker
        });

        MessageView? found = null;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (found is null && DateTime.UtcNow < deadline)
        {
            var rows = await client.GetFromJsonAsync<List<MessageView>>(
                $"/messages/search?text={marker}&limit=10");
            found = rows?.SingleOrDefault();
            if (found is null) await TestPolling.DelayAsync(50);
        }

        Assert.NotNull(found);
        var exact = await client.GetFromJsonAsync<List<MessageView>>(
            $"/messages/search?text={marker}&timestamp={found!.Timestamp}");
        var other = await client.GetFromJsonAsync<List<MessageView>>(
            $"/messages/search?text={marker}&timestamp={found.Timestamp + 1}");

        Assert.Equal(found.Id, Assert.Single(exact!).Id);
        Assert.Empty(other!);
    }
}
