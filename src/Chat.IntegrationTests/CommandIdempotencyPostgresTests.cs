using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DigiTFactory.Libraries.CommandRepository.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>eventstorming/06-scenarios.md S7/Q5: идемпотентный повтор по CorrelationToken на реальном PostgreSQL.</summary>
public sealed class CommandIdempotencyPostgresTests
{
    [Fact]
    public async Task Send_retry_returns_original_id_writes_one_event_and_uses_unique_index()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var token = Guid.NewGuid();
        var request = new
        {
            correlationToken = token,
            product = "Chat",
            role = "@BE",
            to = "@DO",
            text = $"idempotency-{Guid.NewGuid():N}"
        };

        using var firstResponse = await client.PostAsJsonAsync("/messages/send", request);
        using var secondResponse = await client.PostAsJsonAsync("/messages/send", request);

        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        var firstId = await MessageId(firstResponse);
        var secondId = await MessageId(secondResponse);
        Assert.Equal(firstId, secondId);

        using var scope = factory.Services.CreateScope();
        var eventStore = scope.ServiceProvider.GetRequiredService<EventStoreDbContext>();
        Assert.Equal(1, await eventStore.Events.CountAsync(entry => entry.CorrelationToken == token));
        Assert.True(await HasUniqueCorrelationTokenIndex(eventStore));
    }

    [Fact]
    public async Task Attachment_and_read_retries_do_not_write_additional_events()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var messageId = await Send(client, Guid.NewGuid());
        var attachmentToken = Guid.NewGuid();
        var readToken = Guid.NewGuid();
        var attachment = new
        {
            correlationToken = attachmentToken,
            role = "@BE",
            attachmentId = Guid.NewGuid()
        };
        var read = new
        {
            correlationToken = readToken,
            addressee = "@DO"
        };

        using var firstAdd = await client.PostAsJsonAsync($"/messages/{messageId}/attachments", attachment);
        using var secondAdd = await client.PostAsJsonAsync($"/messages/{messageId}/attachments", attachment);
        using var firstRead = await client.PostAsJsonAsync($"/messages/{messageId}/read", read);
        using var secondRead = await client.PostAsJsonAsync($"/messages/{messageId}/read", read);

        Assert.Equal(HttpStatusCode.OK, firstAdd.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondAdd.StatusCode);
        Assert.Equal(HttpStatusCode.OK, firstRead.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondRead.StatusCode);
        Assert.Equal(messageId, await MessageId(secondAdd));
        Assert.Equal(messageId, await MessageId(secondRead));

        using var scope = factory.Services.CreateScope();
        var eventStore = scope.ServiceProvider.GetRequiredService<EventStoreDbContext>();
        Assert.Equal(3, await eventStore.Events.CountAsync(entry => entry.Id == messageId));
        Assert.Equal(1, await eventStore.Events.CountAsync(entry => entry.CorrelationToken == attachmentToken));
        Assert.Equal(1, await eventStore.Events.CountAsync(entry => entry.CorrelationToken == readToken));
    }

    private static async Task<Guid> Send(HttpClient client, Guid token)
    {
        using var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = token,
            product = "Chat",
            role = "@BE",
            to = "@DO",
            text = $"idempotency-{Guid.NewGuid():N}"
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await MessageId(response);
    }

    private static async Task<Guid> MessageId(HttpResponseMessage response)
    {
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("messageId").GetGuid();
    }

    private static async Task<bool> HasUniqueCorrelationTokenIndex(EventStoreDbContext eventStore)
    {
        var connection = eventStore.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync();
        }

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM pg_indexes
            WHERE schemaname = 'Commands'
              AND tablename = 'DomainEvents'
              AND indexname = 'IX_DomainEvents_CorrelationToken'
              AND indexdef LIKE 'CREATE UNIQUE INDEX%';
            """;
        return Convert.ToInt64(await command.ExecuteScalarAsync()) == 1;
    }
}
