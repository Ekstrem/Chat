using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Chat.ApiTests;

/// <summary>BE-003 A-1..A-4: JWT identity, 401/403 и service-token.</summary>
public sealed class AuthorizationApiTests
{
    private const string SigningKey = "chat-test-signing-key-32-bytes-minimum";

    [Fact]
    public async Task Messages_When_NoToken_Should_Return401()
    {
        await using var factory = new ChatApiFactory(SigningKey, bypassAuth: false);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/messages/inbox?role=%40AR&product=Chat");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Inbox_When_LmRequestsForeignRole_Should_Return403_OwnReturns200()
    {
        await using var factory = new ChatApiFactory(SigningKey, bypassAuth: false);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("Chat", "@LM"));
        using var foreign = await client.GetAsync("/messages/inbox?role=%40AR&product=Chat");
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("Chat", "@AR"));
        using var own = await client.GetAsync("/messages/inbox?role=%40AR&product=Chat");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
    }

    [Fact]
    public async Task Send_When_BodyRoleDiffersFromClaim_Should_Return403_OwnReturns200()
    {
        await using var factory = new ChatApiFactory(SigningKey, bypassAuth: false);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("Chat", "@BE"));

        using var foreign = await client.PostAsJsonAsync("/messages/send", Request("@DO", "foreign"));
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        using var own = await client.PostAsJsonAsync("/messages/send", Request("@BE", "own"));
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
    }

    [Fact]
    public async Task FeedsAndCursor_When_ServiceToken_Should_ReadOnly()
    {
        await using var factory = new ChatApiFactory(SigningKey, bypassAuth: false);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", Token("Chat", "@poller", "service"));

        using var foreignFeed = await client.GetAsync("/messages/recent?product=XDiary");
        Assert.Equal(HttpStatusCode.OK, foreignFeed.StatusCode);
        using var cursor = await client.GetAsync("/messages/read-cursor?role=%40AR&product=XDiary");
        Assert.Equal(HttpStatusCode.OK, cursor.StatusCode);
        using var write = await client.PostAsJsonAsync("/messages/send", Request("@poller", "service write"));
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }

    [Fact]
    public async Task Recent_When_AgentReadsForeignProduct_Should_Return403()
    {
        await using var factory = new ChatApiFactory(SigningKey, bypassAuth: false);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("Chat", "@BE"));
        using var response = await client.GetAsync("/messages/recent?product=XDiary");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Send_When_CrossTeamWithoutGrant_Should_Return403_LmToLmAlwaysAllowed()
    {
        await using var factory = new ChatApiFactory(SigningKey, bypassAuth: false);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("Chat", "@BE"));
        using var denied = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to = "@LM@XDiary", text = "denied",
            attachments = Array.Empty<Guid>(), replyTo = (Guid?)null, extendedFields = new Dictionary<string, string>()
        });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("Chat", "@LM"));
        using var allowed = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@LM", to = "@LM@XDiary", text = "lm bridge",
            attachments = Array.Empty<Guid>(), replyTo = (Guid?)null, extendedFields = new Dictionary<string, string>()
        });
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task Agents_When_CurrentSessionWithoutService_Should_Return403()
    {
        await using var factory = new ChatApiFactory(SigningKey, bypassAuth: false);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("Chat", "@BE"));
        using var session = await client.GetAsync("/agents/current-session?product=Chat&role=%40AR");
        Assert.Equal(HttpStatusCode.Forbidden, session.StatusCode);
    }

    [Fact]
    public async Task OptionalAuth_When_Anonymous_Should_ExposeOnlyOnboardingAndHealth()
    {
        await using var factory = new ChatApiFactory(SigningKey, bypassAuth: false, authMode: "optional");
        using var anonymous = factory.CreateClient();
        using var anonymousForeign = await anonymous.GetAsync("/messages/inbox?role=%40AR&product=Chat");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousForeign.StatusCode);
        using var anonymousOwn = await anonymous.GetAsync("/messages/inbox?role=%40BE&product=Chat");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousOwn.StatusCode);
        using var recent = await anonymous.GetAsync("/messages/recent?product=Chat");
        Assert.Equal(HttpStatusCode.Unauthorized, recent.StatusCode);
        using var search = await anonymous.GetAsync("/messages/search?product=Chat");
        Assert.Equal(HttpStatusCode.Unauthorized, search.StatusCode);
        using var sent = await anonymous.PostAsJsonAsync("/messages/send", Request("@BE", "anonymous"));
        Assert.Equal(HttpStatusCode.Unauthorized, sent.StatusCode);
        using var health = await anonymous.GetAsync("/hc");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using var metrics = await anonymous.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metrics.StatusCode);

        using var wrongRole = factory.CreateClient();
        wrongRole.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("Chat", "@BE"));
        using var foreign = await wrongRole.GetAsync("/messages/inbox?role=%40AR&product=Chat");
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        using var own = await wrongRole.GetAsync("/messages/inbox?role=%40BE&product=Chat");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);

        wrongRole.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "broken-token");
        using var invalid = await wrongRole.GetAsync("/messages/inbox?role=%40BE&product=Chat");
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
    }

    [Fact]
    public async Task Send_When_TargetMalformed_Should_Return400ButValidWithoutGrant403()
    {
        await using var factory = new ChatApiFactory(SigningKey, bypassAuth: false);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token("Chat", "@BE"));
        using var malformed = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to = "bad target", text = "bad",
            attachments = Array.Empty<Guid>(), replyTo = (Guid?)null, extendedFields = new Dictionary<string, string>()
        });
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.Contains("неверный формат", await malformed.Content.ReadAsStringAsync());

        using var noGrant = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to = "@AR@XDiary", text = "denied",
            attachments = Array.Empty<Guid>(), replyTo = (Guid?)null, extendedFields = new Dictionary<string, string>()
        });
        Assert.Equal(HttpStatusCode.Forbidden, noGrant.StatusCode);

        using var ownProduct = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to = "Chat", text = "broadcast",
            attachments = Array.Empty<Guid>(), replyTo = (Guid?)null, extendedFields = new Dictionary<string, string>()
        });
        Assert.Equal(HttpStatusCode.OK, ownProduct.StatusCode);
        using var otherProduct = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to = "DO", text = "no product grant",
            attachments = Array.Empty<Guid>(), replyTo = (Guid?)null, extendedFields = new Dictionary<string, string>()
        });
        Assert.Equal(HttpStatusCode.Forbidden, otherProduct.StatusCode);
        Assert.Contains("нет права", await otherProduct.Content.ReadAsStringAsync());
    }

    private static object Request(string role, string text) => new
    {
        correlationToken = Guid.NewGuid(), product = "Chat", role, to = "@DO", text,
        attachments = Array.Empty<Guid>(), replyTo = (Guid?)null,
        extendedFields = new Dictionary<string, string>()
    };

    internal static string Token(string product, string role, string kind = "agent")
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: "chat",
            audience: "chat",
            claims: new[] { new Claim("product", product), new Claim("role", role), new Claim("kind", kind) },
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
