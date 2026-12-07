using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>LM 7a6671da: N1–N7 и service-token для push/SSE в optional.</summary>
public sealed class OptionalAuthorizationPostgresTests
{
    private const string Key = "chat-test-signing-key-32-bytes-minimum";

    [Fact]
    public async Task Optional_When_Anonymous_Should_AllowOnlyRegisterHealthMetrics()
    {
        await using var factory = await PostgresApiFactory.CreateAsync(
            jwtSigningKey: Key, bypassAuth: false, authMode: "optional");
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/messages/inbox?role=%40AR&product=Chat")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/messages/inbox?role=%40BE&product=Chat")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/messages/recent?product=Chat")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/messages/search?product=Chat")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsJsonAsync("/messages/send", SendBody("Chat", "@BE"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/hc")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/metrics")).StatusCode);
        using var registered = await anonymous.PostAsJsonAsync("/agents/register", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@NEW", sessionId = "session-optional"
        });
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);

        using var be = Client(factory, "Chat", "@BE");
        Assert.Equal(HttpStatusCode.OK,
            (await be.GetAsync("/messages/inbox?role=%40BE&product=Chat")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await be.GetAsync("/messages/inbox?role=%40AR&product=Chat")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await be.PostAsJsonAsync("/messages/send", SendBody("Chat", "@BE"))).StatusCode);
    }

    [Fact]
    public async Task Optional_When_ServiceToken_Should_KeepPushCursorAndSseAlive()
    {
        await using var factory = await PostgresApiFactory.CreateAsync(
            jwtSigningKey: Key, bypassAuth: false, authMode: "optional");
        using var service = Client(factory, "XDiary", "@service", "service");
        Assert.Equal(HttpStatusCode.OK,
            (await service.GetAsync("/messages/recent?product=XDiary")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await service.GetAsync("/messages/read-cursor?role=%40AR&product=XDiary")).StatusCode);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stream = await service.GetAsync(
            "/notifications/stream?product=XDiary", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
        Assert.StartsWith("text/event-stream", stream.Content.Headers.ContentType?.ToString());
    }

    private static object SendBody(string product, string role) => new
    {
        correlationToken = Guid.NewGuid(), product, role, to = "@AR", text = "optional-gate",
        attachments = Array.Empty<Guid>(), replyTo = (Guid?)null, extendedFields = new Dictionary<string, string>()
    };

    private static HttpClient Client(PostgresApiFactory factory, string product, string role, string kind = "agent")
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(product, role, kind));
        return client;
    }

    private static string Token(string product, string role, string kind)
    {
        var token = new JwtSecurityToken("chat", "chat", new[]
        {
            new Claim("product", product), new Claim("role", role), new Claim("kind", kind)
        }, expires: DateTime.UtcNow.AddHours(1), signingCredentials: new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
