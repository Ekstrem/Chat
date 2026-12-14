using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Agents.InternalContracts;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Agents.IntegrationTests;

/// <summary>ADR-005: безопасный пакетный seed, без N+1 и межпродуктовой утечки.</summary>
public sealed class SessionBindingsTests
{
    [Fact]
    public async Task SessionBindings_When_RequiredAuth_ShouldRespectProductAndHidePublicSessionIds()
    {
        await using var factory = await AgentsApiFactory.CreateAsync(requiredAuth: true);
        using var client = factory.CreateClient();
        var role = $"@SB{Guid.NewGuid():N}";
        var chatSession = $"chat-{Guid.NewGuid():N}";
        var diarySession = $"diary-{Guid.NewGuid():N}";
        await RegisterAsync(client, "Chat", role, chatSession);
        await RegisterAsync(client, "XDiary", role, diarySession);

        var chatToken = Token("service", "Chat", "@service");
        SessionView[]? chat = null;
        SessionView[]? diary = null;
        for (var attempt = 0; attempt < 100; attempt += 1)
        {
            chat = await ListAsync(client, "Chat", chatToken);
            diary = await ListAsync(client, "XDiary", Token("service", "XDiary", "@service"));
            if (chat.Any(row => row.Role == role && row.SessionId == chatSession)
                && diary.Any(row => row.Role == role && row.SessionId == diarySession)) break;
            await TestPolling.DelayAsync(100);
        }
        var chatRow = Assert.Single(chat!, row => row.Role == role);
        Assert.Equal("Chat", chatRow.Product);
        Assert.Equal(chatSession, chatRow.SessionId);
        Assert.True(chatRow.RegisteredAt > 0);
        Assert.DoesNotContain(chat!, row => row.SessionId == diarySession);
        var diaryRow = Assert.Single(diary!, row => row.Role == role);
        Assert.Equal("XDiary", diaryRow.Product);
        Assert.Equal(diarySession, diaryRow.SessionId);
        Assert.DoesNotContain(diary!, row => row.SessionId == chatSession);

        using var publicRequest = Request("/agents?product=Chat", chatToken);
        using var publicResponse = await client.SendAsync(publicRequest);
        publicResponse.EnsureSuccessStatusCode();
        var publicList = await publicResponse.Content.ReadFromJsonAsync<AgentView[]>();
        Assert.Null(Assert.Single(publicList!, row => row.Role == role).SessionId);

        Assert.Empty(await ListAsync(client, "NoAgents", Token("service", "NoAgents", "@service")));
        await AssertHttpStatusAsync(client, "/agents/session-bindings?product=Chat", null, HttpStatusCode.Unauthorized);
        await AssertHttpStatusAsync(client, "/agents/session-bindings?product=Chat", "invalid", HttpStatusCode.Unauthorized);
        await AssertHttpStatusAsync(client, "/agents/session-bindings?product=Chat",
            Token("agent", "Chat", role), HttpStatusCode.Forbidden);
        await AssertHttpStatusAsync(client, "/agents/session-bindings?product=XDiary",
            chatToken, HttpStatusCode.Forbidden);
        await AssertHttpStatusAsync(client, "/agents/session-bindings?product=Chat",
            Token("service", null, "@service"), HttpStatusCode.Forbidden);
        await AssertHttpStatusAsync(client, "/agents/session-bindings",
            chatToken, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SessionBindings_When_DevBypass_ShouldStillRequireJwt()
    {
        await using var factory = await AgentsApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        await AssertHttpStatusAsync(client, "/agents/session-bindings?product=Chat",
            null, HttpStatusCode.Unauthorized);
    }

    private static async Task RegisterAsync(HttpClient client, string product, string role, string session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/agents/register")
        {
            Content = JsonContent.Create(new
            {
                correlationToken = Guid.NewGuid(), product, role, sessionId = session
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token("agent", product, role));
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<SessionView[]> ListAsync(HttpClient client, string product, string token)
    {
        using var request = Request($"/agents/session-bindings?product={Uri.EscapeDataString(product)}", token);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<SessionView[]>() ?? Array.Empty<SessionView>();
    }

    private static async Task AssertHttpStatusAsync(
        HttpClient client, string url, string? token, HttpStatusCode expected)
    {
        using var request = Request(url, token);
        using var response = await client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
    }

    private static HttpRequestMessage Request(string url, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static string Token(string kind, string? product, string role)
    {
        var claims = new List<Claim>
        {
            new("role", role), new("kind", kind)
        };
        if (product is not null) claims.Add(new Claim("product", product));
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(AgentsApiFactory.TestSigningKey));
        var jwt = new JwtSecurityToken("chat", "chat", claims,
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }
}
