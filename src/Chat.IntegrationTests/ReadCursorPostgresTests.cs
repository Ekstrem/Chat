using System.Net.Http.Json;
using Chat.InternalContracts.Views;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>ReadCursor на реальном PostgreSQL: тот же MV last_read, что и ReadInbox.</summary>
public sealed class ReadCursorPostgresTests
{
    [Fact]
    public async Task ReadCursor_When_PostgresInboxRead_Should_MatchReadUpTo_AndRemainStable()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var recipient = $"@r{Guid.NewGuid():N}";
        using (var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to = recipient,
            text = "postgres-read-cursor", attachments = Array.Empty<Guid>(), replyTo = (Guid?)null,
            extendedFields = new Dictionary<string, string>()
        }))
        {
            response.EnsureSuccessStatusCode();
        }

        InboxView? inbox = null;
        for (var attempt = 0; attempt < 100; attempt++)
        {
            inbox = await client.GetFromJsonAsync<InboxView>(
                $"/messages/inbox?role={Uri.EscapeDataString(recipient)}&product=Chat");
            if (inbox!.Messages.Count > 0) break;
            await TestPolling.DelayAsync(100);
        }
        Assert.NotNull(inbox);
        Assert.Single(inbox.Messages);

        var path = $"/messages/read-cursor?role={Uri.EscapeDataString(recipient)}&product=Chat";
        var first = await client.GetFromJsonAsync<ReadCursorView>(path);
        var second = await client.GetFromJsonAsync<ReadCursorView>(path);
        Assert.Equal(inbox.ReadUpTo, first!.LastReadAt);
        Assert.Equal(first.LastReadAt, second!.LastReadAt);
    }
}
