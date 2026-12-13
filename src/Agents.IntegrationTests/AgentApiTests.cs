using System.Net;
using System.Net.Http.Json;
using Agents.InternalContracts;
using Xunit;

namespace Agents.IntegrationTests;

public sealed class AgentApiTests
{
    [Fact]
    public async Task Register_List_Resolve_Current_Deregister()
    {
        await using var factory = await AgentsApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var role = $"@R{Guid.NewGuid():N}";

        await Register(client, role, "session-1", "Chat");
        var resolved = await WaitFor(client, role, true, "session-1");
        Assert.Equal("session-1", resolved.SessionId);

        var listed = await client.GetFromJsonAsync<AgentView[]>("/agents?product=Chat");
        Assert.Contains(listed!, row => row.Role == role && row.Registered);

        var current = await client.GetFromJsonAsync<SessionView>(
            $"/agents/current-session?product=Chat&role={Uri.EscapeDataString(role)}");
        Assert.Equal("session-1", current!.SessionId);

        using var deregister = await client.PostAsJsonAsync("/agents/deregister", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role
        });
        deregister.EnsureSuccessStatusCode();
        _ = await WaitFor(client, role, false);
    }

    [Fact]
    public async Task CompositeRole_IsRejected_ByDomain()
    {
        await using var factory = await AgentsApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/agents/register", new
        {
            correlationToken = Guid.NewGuid(), product = "XDiary", role = "@DO@DigiTFactory", sessionId = "s"
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("composite role not allowed", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Session_BoundToAnotherIdentity_IsRejected_AndReservationReleased()
    {
        await using var factory = await AgentsApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var first = $"@A{Guid.NewGuid():N}";
        var second = $"@B{Guid.NewGuid():N}";
        const string session = "shared-session";

        await Register(client, first, session, "Chat");
        _ = await WaitFor(client, first, true, session);
        using var rejected = await client.PostAsJsonAsync("/agents/register", new
        {
            correlationToken = Guid.NewGuid(), product = "XDiary", role = second, sessionId = session
        });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("session bound to another identity", await rejected.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var deregister = await client.PostAsJsonAsync("/agents/deregister", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = first
        });
        deregister.EnsureSuccessStatusCode();
        _ = await WaitFor(client, first, false);

        await Register(client, second, session, "XDiary");
        var rebound = await WaitFor(client, second, true, session, "XDiary");
        Assert.Equal(session, rebound.SessionId);
    }

    private static async Task Register(HttpClient client, string role, string sessionId, string product)
    {
        using var response = await client.PostAsJsonAsync("/agents/register", new
        {
            correlationToken = Guid.NewGuid(), product, role, sessionId
        });
        response.EnsureSuccessStatusCode();
    }

    private static async Task<AgentView> WaitFor(
        HttpClient client, string role, bool registered, string? sessionId = null, string product = "Chat")
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            try
            {
                var view = await client.GetFromJsonAsync<AgentView>(
                    $"/agents/resolve?product={Uri.EscapeDataString(product)}&role={Uri.EscapeDataString(role)}");
                if (view?.Registered == registered && (sessionId is null || view.SessionId == sessionId)) return view;
            }
            catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
            {
            }
            await Task.Delay(100);
        }
        throw new TimeoutException($"Agent {role} не достиг registered={registered}");
    }
}
