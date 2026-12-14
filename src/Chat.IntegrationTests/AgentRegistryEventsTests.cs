using System.Net.Http.Json;
using Chat.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>R1 ADR-005: register/deregister публикуют agent-события в durable log.</summary>
public sealed class AgentRegistryEventsTests
{
    [Fact]
    public async Task AgentRegistry_When_RegisterAndDeregister_ShouldPublishAgentEvents()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var role = $"@RG{Guid.NewGuid():N}";
        var sessionId = $"session-{Guid.NewGuid():N}";

        using (var response = await client.PostAsJsonAsync("/agents/register", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role, sessionId
        }))
        {
            response.EnsureSuccessStatusCode();
        }

        var registered = await WaitForEventAsync(factory, "chat.agent-registered.v1", role);
        Assert.Equal(sessionId, registered.Payload.SessionId);
        Assert.Equal("Chat", registered.Payload.Product);

        using (var response = await client.PostAsJsonAsync("/agents/deregister", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role
        }))
        {
            response.EnsureSuccessStatusCode();
        }

        _ = await WaitForEventAsync(factory, "chat.agent-deregistered.v1", role);
    }

    private static async Task<Chat.Storage.IntegrationEventEntry> WaitForEventAsync(
        PostgresApiFactory factory, string eventType, string role)
    {
        for (var attempt = 0; attempt < 100; attempt += 1)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ReadDbContext>();
            var entry = await db.IntegrationEvents.AsNoTracking()
                .Where(item => item.Payload.EventType == eventType && item.Payload.Role == role)
                .OrderByDescending(item => item.Sequence)
                .FirstOrDefaultAsync();
            if (entry is not null) return entry;
            await TestPolling.DelayAsync(100);
        }
        throw new TimeoutException($"{eventType} для {role} не появился в durable log");
    }
}
