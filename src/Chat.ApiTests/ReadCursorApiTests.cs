using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chat.InternalContracts.Views;
using Xunit;

namespace Chat.ApiTests;

/// <summary>ReadCursor: согласован с InboxView.readUpTo и сам не двигает маркер.</summary>
public sealed class ReadCursorApiTests
{
    [Fact]
    public async Task ReadCursor_When_InboxRead_Should_MatchReadUpTo_WithoutMovingCursor()
    {
        await using var factory = new ChatApiFactory();
        using var client = factory.CreateClient();
        var recipient = $"@r{Guid.NewGuid():N}";
        var cursorPath = $"/messages/read-cursor?role={Uri.EscapeDataString(recipient)}&product=Chat";

        var initial = await client.GetFromJsonAsync<ReadCursorView>(cursorPath);
        Assert.Null(initial!.LastReadAt);

        using (var content = JsonContent.Create(new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to = recipient,
            text = "cursor-contract", attachments = Array.Empty<Guid>(), replyTo = (Guid?)null,
            extendedFields = new Dictionary<string, string>()
        }))
        {
            using var response = await client.PostAsync("/messages/send", content);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        // ReadCursor до inbox не двигает маркер: сообщение всё ещё непрочитано.
        Assert.Null((await client.GetFromJsonAsync<ReadCursorView>(cursorPath))!.LastReadAt);
        var inbox = await client.GetFromJsonAsync<InboxView>(
            $"/messages/inbox?role={Uri.EscapeDataString(recipient)}&product=Chat");
        Assert.True(inbox!.ReadUpTo > 0);

        var firstRaw = await client.GetStringAsync(cursorPath);
        var secondRaw = await client.GetStringAsync(cursorPath);
        Assert.Equal(firstRaw, secondRaw);
        var cursor = JsonSerializer.Deserialize<ReadCursorView>(firstRaw,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(inbox.ReadUpTo, cursor!.LastReadAt);
        Assert.Equal("Chat", cursor.Product);
        Assert.Equal(recipient, cursor.Role);

        var secondInbox = await client.GetFromJsonAsync<InboxView>(
            $"/messages/inbox?role={Uri.EscapeDataString(recipient)}&product=Chat");
        Assert.Empty(secondInbox!.Messages);
    }
}
