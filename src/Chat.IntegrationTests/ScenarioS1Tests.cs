using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chat.InternalContracts.Views;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>eventstorming/06-scenarios.md S1: отправил → прочитал → read-receipt → курсор.</summary>
public sealed class ScenarioS1Tests
{
    [Fact]
    public async Task S1_SendInboxRead_Should_RecordReceiptAndEmptyNextInbox()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        const string marker = "S1 read receipt";
        var messageId = await SendAsync(client, marker);

        await WaitForProjectionAsync(client, marker);
        var inbox = await client.GetFromJsonAsync<InboxView>(
            "/messages/inbox?role=%40LM&product=XDiary");
        Assert.Equal(messageId, Assert.Single(inbox!.Messages).MessageId);

        var read = await client.PostAsJsonAsync($"/messages/{messageId}/read", new
        {
            correlationToken = Guid.NewGuid(),
            addressee = "@LM@XDiary"
        });
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        var view = await WaitForProjectionAsync(client, marker, view => view.ReadReceipts.Count > 0);
        var receipt = Assert.Single(view.ReadReceipts);
        Assert.Equal("@LM", receipt.Role);
        Assert.True(receipt.Moment > 0);

        var second = await client.GetFromJsonAsync<InboxView>(
            "/messages/inbox?role=%40LM&product=XDiary");
        Assert.Empty(second!.Messages);
    }

    private static async Task<Guid> SendAsync(HttpClient client, string text)
    {
        var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(),
            product = "Chat",
            role = "@BE",
            to = "@LM@XDiary",
            text
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("messageId").GetGuid();
    }

    private static async Task<MessageView> WaitForProjectionAsync(
        HttpClient client, string text, Func<MessageView, bool>? ready = null)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var rows = await client.GetFromJsonAsync<List<MessageView>>(
                $"/messages/search?text={Uri.EscapeDataString(text)}&limit=10");
            var view = rows?.SingleOrDefault();
            if (view is not null && (ready?.Invoke(view) ?? true)) return view;
            await TestPolling.DelayAsync(50);
        }
        throw new TimeoutException($"Проекция {text} не появилась");
    }
}
