using System.Net.Http.Json;
using Chat.InternalContracts.Agents;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>BE-003: Agent session lifecycle на реальном PostgreSQL.</summary>
public sealed class AgentSessionPostgresTests
{
    [Fact]
    public async Task Agent_When_ReregisterAndDeregister_Should_ReplaceAndClearSession()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var role = $"@r{Guid.NewGuid():N}";
        await Register(client, role, "session-old");
        _ = await WaitForState(client, role, true, "session-old");
        await Register(client, role, "session-new");

        var resolved = await WaitForState(client, role, true, "session-new");
        Assert.Equal("session-new", resolved.SessionId);
        var listed = await client.GetFromJsonAsync<AgentView[]>("/agents?product=Chat");
        Assert.All(listed!, item => Assert.Null(item.SessionId));

        using var deregister = await client.PostAsJsonAsync("/agents/deregister", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role
        });
        deregister.EnsureSuccessStatusCode();
        var unbound = await WaitForState(client, role, false);
        Assert.Null(unbound.SessionId);
    }

    private static async Task Register(HttpClient client, string role, string sessionId)
    {
        using var response = await client.PostAsJsonAsync("/agents/register", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role, sessionId
        });
        response.EnsureSuccessStatusCode();
    }

    private static async Task<AgentView> WaitForState(HttpClient client, string role, bool registered, string? sessionId = null)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            try
            {
                var view = await client.GetFromJsonAsync<AgentView>(
                    $"/agents/resolve?product=Chat&role={Uri.EscapeDataString(role)}");
                if (view?.Registered == registered && (sessionId is null || view.SessionId == sessionId)) return view;
            }
            catch (HttpRequestException exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // Проекция асинхронна: до первой строки agents resolve возвращает 404.
            }
            await Task.Delay(100);
        }
        throw new TimeoutException($"Agent {role} не достиг registered={registered}");
    }
}
