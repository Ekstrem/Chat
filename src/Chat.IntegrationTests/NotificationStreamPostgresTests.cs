using System.Net.Http.Json;
using System.Text;
using Chat.Storage;
using DigiTFactory.Libraries.CommandRepository.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>BE-172/SSE: HTTP-поток живёт при legacy-событии и heartbeat >60с.</summary>
public sealed class NotificationStreamPostgresTests
{
    [Fact]
    public async Task Stream_WhenLegacyEventCannotBeDeserialized_ShouldStayAliveAndSkipIt()
    {
        await using var factory = await PostgresApiFactory.CreateAsync(sseHeartbeatMs: 100);
        using var client = factory.CreateClient();
        await InsertBrokenSendMessageAsync(factory);

        using (var scope = factory.Services.CreateScope())
        {
            var log = scope.ServiceProvider.GetRequiredService<IntegrationEventLog>();
            await log.SynchronizeFromEventStoreAsync(CancellationToken.None);
        }

        using var response = await client.GetAsync("/notifications/stream?product=Chat", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        await using var stream = await response.Content.ReadAsStreamAsync();
        var text = await ReadUntilAsync(stream, ": heartbeat", TimeSpan.FromSeconds(10));
        Assert.Contains(": heartbeat", text, StringComparison.Ordinal);

        // Последующее живое событие доставляется в тот же поток.
        using var send = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(),
            product = "Chat",
            role = "@BE",
            to = "@DO",
            text = "after legacy"
        });
        send.EnsureSuccessStatusCode();
        var frame = await ReadUntilAsync(stream, "chat.message-addressed.v1", TimeSpan.FromSeconds(10));
        Assert.Contains("chat.message-addressed.v1", frame, StringComparison.Ordinal);
    }

    [Fact(Timeout = 90000)]
    public async Task Stream_ShouldLiveLongerThan60Seconds_WithHeartbeat15s()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/notifications/stream?product=Chat", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        await using var stream = await response.Content.ReadAsStreamAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(61));
        var buffer = new byte[4096];
        var text = new StringBuilder();
        try
        {
            while (!timeout.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer, timeout.Token);
                if (read == 0) break;
                text.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }
        }
        catch (OperationCanceledException)
        {
        }

        var heartbeats = CountOccurrences(text.ToString(), ": heartbeat");
        Assert.True(heartbeats >= 3, $"ожидалось >=3 heartbeat за 61с, получено {heartbeats}");
    }

    private static async Task InsertBrokenSendMessageAsync(PostgresApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var eventStore = scope.ServiceProvider.GetRequiredService<EventStoreDbContext>();
        await eventStore.Database.OpenConnectionAsync();
        await using var command = eventStore.Database.GetDbConnection().CreateCommand();
        command.CommandText = """
            INSERT INTO "Commands"."DomainEvents"
                ("Id", "Version", "CorrelationToken", "BoundedContext", "CommandName", "SubjectName", "ChangedValueObjectsJson", "Result", "CreatedAt")
            VALUES (@id, @version, @token, 'Chat', 'SendMessage', '@BE', '[1,2,3]'::jsonb, 'Success', now())
            """;
        command.Parameters.Add(new NpgsqlParameter("id", Guid.NewGuid()));
        command.Parameters.Add(new NpgsqlParameter("version", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        command.Parameters.Add(new NpgsqlParameter("token", Guid.NewGuid()));
        await command.ExecuteNonQueryAsync();
        await eventStore.Database.CloseConnectionAsync();
    }

    private static async Task<string> ReadUntilAsync(Stream stream, string marker, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var buffer = new byte[4096];
        var text = new StringBuilder();
        while (!text.ToString().Contains(marker, StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer, cts.Token);
            if (read == 0) break;
            text.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }
        return text.ToString();
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }
}
