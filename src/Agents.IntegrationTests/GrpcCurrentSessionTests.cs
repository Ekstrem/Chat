using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Agents.Api.Grpc.V1;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Agents.IntegrationTests;

/// <summary>Пилот: один ReadModel-путь REST/gRPC и настоящий grpc-status при required auth.</summary>
public sealed class GrpcCurrentSessionTests
{
    [Fact]
    public async Task CurrentSession_When_RequiredAuth_ShouldMatchRestAndReturnGrpcStatuses()
    {
        await using var factory = await AgentsApiFactory.CreateAsync(requiredAuth: true, grpcPilot: true);
        using var rest = factory.CreateClient();
        var role = $"@GP{Guid.NewGuid():N}";
        var sessionId = $"session-{Guid.NewGuid():N}";
        using (var register = new HttpRequestMessage(HttpMethod.Post, "/agents/register"))
        {
            register.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token("agent", role));
            register.Content = JsonContent.Create(new
            {
                correlationToken = Guid.NewGuid(), product = "Chat", role, sessionId
            });
            using var response = await rest.SendAsync(register);
            response.EnsureSuccessStatusCode();
        }

        var serviceToken = Token("service", "@service");
        Agents.InternalContracts.SessionView? expected = null;
        for (var attempt = 0; attempt < 100; attempt += 1)
        {
            using var restRequest = new HttpRequestMessage(
                HttpMethod.Get, $"/agents/current-session?product=Chat&role={Uri.EscapeDataString(role)}");
            restRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", serviceToken);
            using var restResponse = await rest.SendAsync(restRequest);
            if (restResponse.IsSuccessStatusCode)
            {
                expected = await restResponse.Content.ReadFromJsonAsync<Agents.InternalContracts.SessionView>();
                break;
            }
            Assert.Equal(HttpStatusCode.NotFound, restResponse.StatusCode);
            await TestPolling.DelayAsync(100);
        }
        Assert.NotNull(expected);

        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = factory.Server.CreateHandler()
        });
        var client = new AgentsQueryService.AgentsQueryServiceClient(channel);
        var headers = Bearer(serviceToken);
        var call = client.CurrentSessionAsync(new CurrentSessionRequest
        {
            Product = "Chat", Role = role
        }, headers);
        var actual = await call;
        Assert.Equal(StatusCode.OK, call.GetStatus().StatusCode);
        Assert.Equal(expected.Product, actual.Product);
        Assert.Equal(expected.Role, actual.Role);
        Assert.Equal(expected.SessionId, actual.SessionId);
        Assert.Equal(expected.RegisteredAt, actual.RegisteredAt);

        using var missingRest = new HttpRequestMessage(
            HttpMethod.Get, "/agents/current-session?product=Chat&role=%40missing");
        missingRest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", serviceToken);
        using var missingResponse = await rest.SendAsync(missingRest);
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
        await AssertGrpcStatusAsync(client, "@missing", headers, StatusCode.NotFound);
        await AssertGrpcStatusAsync(client, role, null, StatusCode.Unauthenticated);
        await AssertGrpcStatusAsync(client, role, Bearer("invalid-token"), StatusCode.Unauthenticated);
        var agentToken = Token("agent", role);
        foreach (var targetRole in new[] { role, "@missing" })
        {
            using var forbiddenRest = new HttpRequestMessage(HttpMethod.Get,
                $"/agents/current-session?product=Chat&role={Uri.EscapeDataString(targetRole)}");
            forbiddenRest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agentToken);
            using var forbiddenResponse = await rest.SendAsync(forbiddenRest);
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenResponse.StatusCode);
            await AssertGrpcStatusAsync(client, targetRole, Bearer(agentToken), StatusCode.PermissionDenied);
        }

        // Отдельно проверяем wire: настоящий grpc-status в трейлере, не синтез из HTTP 401/403.
        await AssertWireStatusAsync(rest, role, serviceToken, "0");
        await AssertWireStatusAsync(rest, "@missing", serviceToken, "5");
        await AssertWireStatusAsync(rest, role, null, "16");
        await AssertWireStatusAsync(rest, role, agentToken, "7");
    }

    [Fact]
    public async Task CurrentSession_When_GrpcDisabled_ShouldNotExposeEndpoint()
    {
        await using var factory = await AgentsApiFactory.CreateAsync(requiredAuth: true);
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post,
            "/chat.agents.v1.AgentsQueryService/CurrentSession")
        {
            Version = HttpVersion.Version20,
            Content = new ByteArrayContent(new byte[5])
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(response.Headers.Contains("grpc-status"));
        await AssertNoGrpcEndpointAsync(client);
    }

    [Fact]
    public async Task CurrentSession_When_DevBypassFlagEnabled_ShouldFailClosed()
    {
        await using var factory = await AgentsApiFactory.CreateAsync(grpcPilot: true);
        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("AuthMode=required", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CurrentSession_When_ProductionFlagEnabled_ShouldNotExposeEndpoint()
    {
        await using var factory = await AgentsApiFactory.CreateAsync(
            requiredAuth: true, grpcPilot: true, production: true);
        using var client = factory.CreateClient();
        await AssertNoGrpcEndpointAsync(client);
    }

    private static async Task AssertNoGrpcEndpointAsync(HttpClient client)
    {
        var payload = new CurrentSessionRequest { Product = "Chat", Role = "@missing" }.ToByteArray();
        var frame = new byte[payload.Length + 5];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1, 4), payload.Length);
        payload.CopyTo(frame.AsSpan(5));
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "/chat.agents.v1.AgentsQueryService/CurrentSession")
        {
            Version = HttpVersion.Version20,
            Content = new ByteArrayContent(frame)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token("service", "@service"));
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(response.Headers.Contains("grpc-status"));
        Assert.False(response.TrailingHeaders.Contains("grpc-status"));
    }

    private static async Task AssertWireStatusAsync(HttpClient client, string role, string? token, string status)
    {
        var payload = new CurrentSessionRequest { Product = "Chat", Role = role }.ToByteArray();
        var frame = new byte[payload.Length + 5];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1, 4), payload.Length);
        payload.CopyTo(frame.AsSpan(5));
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "/chat.agents.v1.AgentsQueryService/CurrentSession")
        {
            Version = HttpVersion.Version20,
            Content = new ByteArrayContent(frame)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        request.Headers.TryAddWithoutValidation("te", "trailers");
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        _ = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("application/grpc", response.Content.Headers.ContentType?.MediaType, StringComparison.Ordinal);
        Assert.True(response.Headers.Contains("grpc-status") || response.TrailingHeaders.Contains("grpc-status"));
        var code = response.Headers.TryGetValues("grpc-status", out var header)
            ? header.Single()
            : response.TrailingHeaders.GetValues("grpc-status").Single();
        Assert.Equal(status, code);
    }

    private static async Task AssertGrpcStatusAsync(AgentsQueryService.AgentsQueryServiceClient client,
        string role, Metadata? headers, StatusCode expected)
    {
        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.CurrentSessionAsync(new CurrentSessionRequest { Product = "Chat", Role = role }, headers));
        Assert.Equal(expected, exception.StatusCode);
    }

    private static Metadata Bearer(string token) => new() { { "authorization", $"Bearer {token}" } };

    private static string Token(string kind, string role)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(AgentsApiFactory.TestSigningKey));
        var jwt = new JwtSecurityToken("chat", "chat", new[]
        {
            new Claim("product", "Chat"), new Claim("role", role), new Claim("kind", kind)
        }, expires: DateTime.UtcNow.AddMinutes(10), signingCredentials: new SigningCredentials(key,
            SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }
}
