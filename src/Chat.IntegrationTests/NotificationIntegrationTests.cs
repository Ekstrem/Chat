using System.Text.Json;
using System.Net.Http.Json;
using Chat.InternalContracts;
using Chat.Storage;
using DigiTFactory.Libraries.SeedWorks.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>BE-170..172: Published Language, durable log, SSE replay/heartbeat.</summary>
public sealed class NotificationIntegrationTests
{
    [Fact]
    public void Translation_When_MultiAddressee_Should_FanoutWithoutText_AndStableEventId()
    {
        var messageId = Guid.NewGuid();
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO + @TE@XDiary", "секретный текст", null, null, null);

        var first = AddressedIntegrationEventFactory.FromDomain(result.Event);
        var second = AddressedIntegrationEventFactory.FromDomain(result.Event);

        Assert.Equal(2, first.Count);
        Assert.Equal(first.Select(item => item.EventId), second.Select(item => item.EventId));
        Assert.Equal(new[] { "@DO@Chat", "@TE@XDiary" }, first.Select(item => item.To).ToArray());
        Assert.All(first, item => Assert.Equal(1000, item.Version));
        var json = JsonSerializer.Serialize(first[0], new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.DoesNotContain("text", json);
        Assert.DoesNotContain("attachments", json);
        Assert.DoesNotContain("extendedFields", json);
    }

    [Fact]
    public async Task IntegrationLog_When_ReplayAndRecovery_Should_BeIdempotentAndByteEquivalent()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var recipient = $"@r{Guid.NewGuid():N}";
        var firstMessage = await SendAsync(client, recipient, "one");
        var secondMessage = await SendAsync(client, recipient, "two");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReadDbContext>();
        var log = scope.ServiceProvider.GetRequiredService<IntegrationEventLog>();
        var entries = await db.IntegrationEvents.AsNoTracking().OrderBy(row => row.Sequence).ToListAsync();
        Assert.Equal(2, entries.Count);
        var firstId = entries[0].Id;
        var secondId = entries[1].Id;
        var secondJson = JsonSerializer.Serialize(entries[1].Payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        await log.SynchronizeFromEventStoreAsync(CancellationToken.None);
        Assert.Equal(2, await db.IntegrationEvents.CountAsync());
        var replay = await log.ReplayAfterAsync(firstId.ToString(), "Chat", CancellationToken.None);
        Assert.Equal(secondId, Assert.Single(replay).Id);
        Assert.Equal(secondJson, JsonSerializer.Serialize(replay[0].Payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        await Assert.ThrowsAsync<UnknownIntegrationCursorException>(() =>
            log.ReplayAfterAsync(Guid.NewGuid().ToString(), "Chat", CancellationToken.None));

        // Имитация crash «domain commit есть, integration log потерян».
        db.IntegrationEvents.Remove(db.IntegrationEvents.Single(row => row.Id == secondId));
        await db.SaveChangesAsync();
        await log.SynchronizeFromEventStoreAsync(CancellationToken.None);
        var restored = await db.IntegrationEvents.AsNoTracking().SingleAsync(row => row.Id == secondId);
        Assert.Equal(secondJson, JsonSerializer.Serialize(restored.Payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal(firstMessage, entries[0].Payload.MessageId);
        Assert.Equal(secondMessage, restored.Payload.MessageId);
    }

    [Fact]
    public async Task Sse_When_ReconnectAfterFirst_Should_ReturnSecondFrame()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var recipient = $"@r{Guid.NewGuid():N}";
        await SendAsync(client, recipient, "first");
        await SendAsync(client, recipient, "second");
        using var scope = factory.Services.CreateScope();
        var entries = await scope.ServiceProvider.GetRequiredService<ReadDbContext>().IntegrationEvents
            .AsNoTracking().OrderBy(row => row.Sequence).ToListAsync();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/notifications/stream?product=Chat");
        request.Headers.Add("Last-Event-ID", entries[0].Id.ToString());
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-cache", response.Headers.CacheControl?.ToString() ?? string.Empty);

        using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);
        var id = await reader.ReadLineAsync();
        var eventType = await reader.ReadLineAsync();
        var data = await reader.ReadLineAsync();
        Assert.Equal($"id: {entries[1].Id}", id);
        Assert.Equal("event: chat.message-addressed.v1", eventType);
        Assert.StartsWith("data: ", data);
        using var payload = JsonDocument.Parse(data![6..]);
        Assert.Equal(entries[1].Payload.Version, payload.RootElement.GetProperty("version").GetInt64());
        Assert.Equal(entries[1].Payload.MessageId, payload.RootElement.GetProperty("messageId").GetGuid());
    }

    [Fact]
    public async Task Sse_When_IdleAndUnknownCursor_Should_HeartbeatAndRejectUnknown()
    {
        await using var factory = await PostgresApiFactory.CreateAsync(sseHeartbeatMs: 50);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(
            "/notifications/stream?product=Chat", HttpCompletionOption.ResponseHeadersRead);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        Assert.Equal(": heartbeat", await reader.ReadLineAsync());

        using var request = new HttpRequestMessage(HttpMethod.Get, "/notifications/stream?product=Chat");
        request.Headers.Add("Last-Event-ID", Guid.NewGuid().ToString());
        using var missing = await client.SendAsync(request);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, missing.StatusCode);
    }

    [Fact]
    public void IntegrationHub_When_SlowSubscriber_Should_CloseBoundedChannel()
    {
        var hub = new IntegrationEventHub();
        var subscription = hub.Subscribe();
        for (var index = 0; index < 300; index++)
        {
            hub.Publish(new IntegrationEventEntry { Id = Guid.NewGuid() });
        }
        var remaining = subscription.Reader.Count;
        Assert.Equal(256, remaining);
        while (subscription.Reader.TryRead(out _)) { }
        Assert.True(subscription.Reader.Completion.IsCompleted);
        hub.Unsubscribe(subscription.Id);
    }

    private static async Task<Guid> SendAsync(HttpClient client, string to, string text)
    {
        using var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to, text,
            attachments = Array.Empty<Guid>(), replyTo = (Guid?)null,
            extendedFields = new Dictionary<string, string>()
        });
        response.EnsureSuccessStatusCode();
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("messageId").GetGuid();
    }
}
