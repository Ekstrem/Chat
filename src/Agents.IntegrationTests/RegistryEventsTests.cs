using System.Net.Http.Json;
using Agents.InternalContracts;
using Agents.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Agents.IntegrationTests;

/// <summary>R1 ADR-005 на отдельном сервисе Agents: register/deregister → registry log.</summary>
public sealed class RegistryEventsTests
{
    [Fact]
    public async Task AgentRegistry_When_RegisterAndDeregister_ShouldPublishRegistryEvents()
    {
        await using var factory = await AgentsApiFactory.CreateAsync();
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

        var registered = await WaitForAsync(factory, AgentRegistryEvent.RegisteredType, role);
        Assert.Equal(sessionId, registered.Payload.SessionId);
        Assert.Equal("Chat", registered.Payload.Product);

        // Идемпотентный re-register той же пары не меняет агрегат → нового события быть не должно.
        using (var response = await client.PostAsJsonAsync("/agents/register", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role, sessionId
        }))
        {
            response.EnsureSuccessStatusCode();
        }
        await TestPolling.DelayAsync(300);
        Assert.Equal(1, await CountAsync(factory, AgentRegistryEvent.RegisteredType, role));

        using (var response = await client.PostAsJsonAsync("/agents/deregister", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role
        }))
        {
            response.EnsureSuccessStatusCode();
        }

        _ = await WaitForAsync(factory, AgentRegistryEvent.DeregisteredType, role);
    }

    private static async Task<int> CountAsync(
        AgentsApiFactory factory, string eventType, string role)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AgentsDbContext>();
        return await db.RegistryEvents.AsNoTracking()
            .CountAsync(item => item.Payload.EventType == eventType && item.Payload.Role == role);
    }

    private static async Task<RegistryEventEntry> WaitForAsync(
        AgentsApiFactory factory, string eventType, string role)
    {
        for (var attempt = 0; attempt < 100; attempt += 1)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AgentsDbContext>();
            var entry = await db.RegistryEvents.AsNoTracking()
                .Where(item => item.Payload.EventType == eventType && item.Payload.Role == role)
                .OrderByDescending(item => item.Sequence)
                .FirstOrDefaultAsync();
            if (entry is not null) return entry;
            await TestPolling.DelayAsync(100);
        }
        throw new TimeoutException($"{eventType} для {role} не появился в registry log Agents");
    }
}
