using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chat.InternalContracts.Views;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>eventstorming/07-migration-file-to-chat.md S5: полный cross-product диалог и replyTo-цепочка.</summary>
public sealed class CrossProductDialogTests
{
    [Fact]
    public async Task Dialog_When_RolesUseDifferentProducts_Should_RoundTripInBothInboxes()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var a = await SendAsync(client, "Chat", "@R1", "@R2@XDiary", "A→B", null);
        var b = await SendAsync(client, "XDiary", "@R2", "@R1@Chat", "B→A", a);
        var c = await SendAsync(client, "Chat", "@R1", "@R2@XDiary", "A→B follow-up", b);

        var inboxA = await WaitInboxAsync(client, "@R1", "Chat", 1);
        var inboxB = await WaitInboxAsync(client, "@R2", "XDiary", 2);

        Assert.Equal(b, Assert.Single(inboxA.Messages).MessageId);
        Assert.Equal(new[] { a, c }, inboxB.Messages.Select(row => row.MessageId).ToArray());
        Assert.Equal(a, Assert.Single(await SearchAsync(client, "B→A")).ReplyTo);
        Assert.Equal(b, Assert.Single(await SearchAsync(client, "A→B follow-up")).ReplyTo);
    }

    [Fact]
    public async Task Dialog_When_SameTagCrossesProducts_Should_ReplyAndRemainVisible()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var first = await SendAsync(client, "Chat", "@BE", "@BE", "same-tag first", null);
        var second = await SendAsync(client, "XDiary", "@BE", "@BE", "same-tag second", first);

        var chat = await WaitInboxAsync(client, "@BE", "Chat", 2);
        var xdiary = await WaitInboxAsync(client, "@BE", "XDiary", 2);

        Assert.Equal(new[] { first }, chat.Messages.Select(row => row.MessageId).ToArray());
        Assert.Equal(new[] { second }, xdiary.Messages.Select(row => row.MessageId).ToArray());
        Assert.Equal(first, Assert.Single(await SearchAsync(client, "same-tag second")).ReplyTo);
    }

    private static async Task<Guid> SendAsync(
        HttpClient client, string product, string role, string to, string text, Guid? replyTo)
    {
        var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(),
            product,
            role,
            to,
            text,
            replyTo
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("messageId").GetGuid();
    }

    private static async Task<InboxView> WaitInboxAsync(
        HttpClient client, string role, string product, int expected)
    {
        // Search не двигает курсор: ждём полную проекцию до однократного inbox-чтения.
        // Polling самого inbox потреблял бы частично спроецированные сообщения.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var projected = await client.GetFromJsonAsync<List<MessageView>>(
                $"/messages/search?to={Uri.EscapeDataString(role)}&limit=100");
            if (projected is not null && projected.Count >= expected) break;
            await TestPolling.DelayAsync(50);
        }

        return await client.GetFromJsonAsync<InboxView>(
            $"/messages/inbox?role={Uri.EscapeDataString(role)}&product={Uri.EscapeDataString(product)}")
               ?? throw new TimeoutException($"Inbox {role}/{product} не вернулся после проекции");
    }

    private static async Task<List<MessageView>> SearchAsync(HttpClient client, string text)
        => await client.GetFromJsonAsync<List<MessageView>>(
            $"/messages/search?text={Uri.EscapeDataString(text)}&limit=10")
           ?? new List<MessageView>();
}
