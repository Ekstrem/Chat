using System.Net.Http.Json;
using Xunit;

namespace Messages.IntegrationTests;

public sealed class MessageApiTests
{
    [Fact]
    public async Task Send_ThenRecentAndInbox_OnRealPostgres()
    {
        await using var factory = await MessagesApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var text = $"integration-{Guid.NewGuid():N}";

        using var send = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(),
            product = "Chat",
            role = "@BE",
            to = "@DO",
            text
        });
        send.EnsureSuccessStatusCode();
        var result = await send.Content.ReadFromJsonAsync<SendResult>();
        Assert.True(result!.Success);

        var recent = await WaitForAsync<RecentView>(
            client, "/messages/recent?limit=20",
            view => view.Messages.Any(message => message.Text == text && message.From == "@BE"));
        Assert.Contains(recent.Messages, message => message.Text == text && message.From == "@BE");

        var inbox = await WaitForAsync<InboxView>(
            client, "/messages/inbox?role=%40DO&product=Chat",
            view => view.Messages.Any(message => message.Text == text));
        Assert.Contains(inbox.Messages, message => message.Text == text);
    }

    private static async Task<T> WaitForAsync<T>(HttpClient client, string url, Func<T, bool> predicate)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            try
            {
                var value = await client.GetFromJsonAsync<T>(url);
                if (value is not null && predicate(value)) return value;
            }
            catch (HttpRequestException)
            {
            }
            await Task.Delay(100);
        }
        throw new TimeoutException($"проекция не появилась: {url}");
    }

    private sealed record SendResult(bool Success, Guid MessageId);
    private sealed record RecentView(List<RecentMessage> Messages);
    private sealed record RecentMessage(string Text, string From);
    private sealed record InboxView(List<InboxMessage> Messages);
    private sealed record InboxMessage(string Text);
}
