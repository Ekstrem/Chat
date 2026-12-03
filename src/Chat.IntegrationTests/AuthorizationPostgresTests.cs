using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>A-1..A-4, A-8..A-10 на production PostgreSQL composition root.</summary>
public sealed class AuthorizationPostgresTests
{
    private const string Key = "chat-test-signing-key-32-bytes-minimum";

    [Fact]
    public async Task Authorization_When_PostgresHost_Should_EnforceIdentityServiceAndLmPolicy()
    {
        await using var factory = await PostgresApiFactory.CreateAsync(jwtSigningKey: Key, bypassAuth: false);
        using var anonymous = factory.CreateClient();
        using var noToken = await anonymous.GetAsync("/messages/inbox?role=%40AR&product=Chat");
        Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);

        using var lm = Client(factory, "Chat", "@LM");
        using var foreign = await lm.GetAsync("/messages/inbox?role=%40AR&product=Chat");
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        using var ar = Client(factory, "Chat", "@AR");
        using var own = await ar.GetAsync("/messages/inbox?role=%40AR&product=Chat");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);

        using var be = Client(factory, "Chat", "@BE");
        using var impersonation = await Send(be, "Chat", "@DO", "@AR");
        Assert.Equal(HttpStatusCode.Forbidden, impersonation.StatusCode);
        using var cross = await Send(be, "Chat", "@BE", "@AR@XDiary");
        Assert.Equal(HttpStatusCode.Forbidden, cross.StatusCode);

        using var service = Client(factory, "Chat", "@poller", "service");
        using var feed = await service.GetAsync("/messages/recent?product=XDiary");
        Assert.Equal(HttpStatusCode.OK, feed.StatusCode);
        using var serviceWrite = await Send(service, "Chat", "@poller", "@AR");
        Assert.Equal(HttpStatusCode.Forbidden, serviceWrite.StatusCode);

        using var lmBridge = await Send(lm, "Chat", "@LM", "@LM@XDiary");
        Assert.Equal(HttpStatusCode.OK, lmBridge.StatusCode);
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, string product, string role, string to)
        => await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product, role, to, text = "auth-pg",
            attachments = Array.Empty<Guid>(), replyTo = (Guid?)null, extendedFields = new Dictionary<string, string>()
        });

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
