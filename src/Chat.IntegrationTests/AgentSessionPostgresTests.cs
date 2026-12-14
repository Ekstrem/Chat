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

    [Fact]
    public async Task Agents_WithoutProduct_Should_ListAllRegisteredProducts()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var chatRole = $"@chat{Guid.NewGuid():N}";
        var xdiaryRole = $"@xd{Guid.NewGuid():N}";
        await Register(client, chatRole, "chat-session", "Chat");
        await Register(client, xdiaryRole, "xdiary-session", "XDiary");
        _ = await WaitForState(client, chatRole, true, "chat-session", "Chat");
        _ = await WaitForState(client, xdiaryRole, true, "xdiary-session", "XDiary");

        var listed = await client.GetFromJsonAsync<AgentView[]>("/agents");

        Assert.Contains(listed!, item => item.Role == chatRole && item.Product == "Chat" && item.SessionId is null);
        Assert.Contains(listed!, item => item.Role == xdiaryRole && item.Product == "XDiary" && item.SessionId is null);
    }

    [Fact]
    public async Task Agent_WhenSessionBoundToAnotherIdentity_ShouldRejectWithoutRebind()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var owner = $"@owner{Guid.NewGuid():N}";
        var intruder = $"@other{Guid.NewGuid():N}";
        const string sessionId = "shared-session";
        await Register(client, owner, sessionId, "Chat");
        _ = await WaitForState(client, owner, true, sessionId, "Chat");

        using var rejected = await client.PostAsJsonAsync("/agents/register", new
        {
            correlationToken = Guid.NewGuid(), product = "XDiary", role = intruder, sessionId
        });

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, rejected.StatusCode);
        var body = await rejected.Content.ReadAsStringAsync();
        Assert.Contains("session bound to another identity", body, StringComparison.Ordinal);
        var original = await WaitForState(client, owner, true, sessionId, "Chat");
        Assert.Equal(sessionId, original.SessionId);
    }

    [Fact]
    public async Task Agent_WhenConcurrentRegisterSharesSession_Should_ReturnDomainConflictNot500()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var sessionId = $"race-{Guid.NewGuid():N}";
        var firstRole = $"@first{Guid.NewGuid():N}";
        var secondRole = $"@second{Guid.NewGuid():N}";

        var responses = await Task.WhenAll(
            client.PostAsJsonAsync("/agents/register", new
            {
                correlationToken = Guid.NewGuid(), product = "Chat", role = firstRole, sessionId
            }),
            client.PostAsJsonAsync("/agents/register", new
            {
                correlationToken = Guid.NewGuid(), product = "XDiary", role = secondRole, sessionId
            }));

        Assert.DoesNotContain(responses, response => (int)response.StatusCode >= 500);
        var conflict = responses.SingleOrDefault(response => response.StatusCode == System.Net.HttpStatusCode.BadRequest);
        Assert.NotNull(conflict);
        Assert.Contains("session bound to another identity", await conflict.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Agent_WhenRejectedOrDeregistered_Should_ReleaseSessionReservation()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var sessionId = $"released-{Guid.NewGuid():N}";
        using var rejected = await client.PostAsJsonAsync("/agents/register", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@DO@DigiTFactory", sessionId
        });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, rejected.StatusCode);

        var first = $"@first{Guid.NewGuid():N}";
        await Register(client, first, sessionId, "XDiary");
        _ = await WaitForState(client, first, true, sessionId, "XDiary");
        using var deregister = await client.PostAsJsonAsync("/agents/deregister", new
        {
            correlationToken = Guid.NewGuid(), product = "XDiary", role = first
        });
        deregister.EnsureSuccessStatusCode();
        _ = await WaitForState(client, first, false, product: "XDiary");

        var second = $"@second{Guid.NewGuid():N}";
        await Register(client, second, sessionId, "Chat");
        var rebound = await WaitForState(client, second, true, sessionId, "Chat");
        Assert.Equal(sessionId, rebound.SessionId);
    }

    [Fact]
    public async Task Agent_WhenSessionIdEmpty_Should_RejectWithoutRebind()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var role = $"@empty{Guid.NewGuid():N}";
        using var rejected = await client.PostAsJsonAsync("/agents/register", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role, sessionId = ""
        });

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, rejected.StatusCode);
        var body = await rejected.Content.ReadAsStringAsync();
        Assert.Contains("sessionId", body, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task Register(HttpClient client, string role, string sessionId, string product = "Chat")
    {
        using var response = await client.PostAsJsonAsync("/agents/register", new
        {
            correlationToken = Guid.NewGuid(), product, role, sessionId
        });
        response.EnsureSuccessStatusCode();
    }

    private static async Task<AgentView> WaitForState(HttpClient client, string role, bool registered, string? sessionId = null, string product = "Chat")
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            try
            {
                var view = await client.GetFromJsonAsync<AgentView>(
                    $"/agents/resolve?product={Uri.EscapeDataString(product)}&role={Uri.EscapeDataString(role)}");
                if (view?.Registered == registered && (sessionId is null || view.SessionId == sessionId)) return view;
            }
            catch (HttpRequestException exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // Проекция асинхронна: до первой строки agents resolve возвращает 404.
            }
            await TestPolling.DelayAsync(100);
        }
        throw new TimeoutException($"Agent {role} не достиг registered={registered}");
    }
}
