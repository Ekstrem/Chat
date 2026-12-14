using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using DigiTFactory.Libraries.CommandRepository.Postgres;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using Messages.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Messages.IntegrationTests;

public sealed class DevVerdictAttestationTests
{
    private const string Key = "test-jwt-key-only-dev-0123456789-abcdefghijk";
    private const string AttestationKey = "test-independent-attestation-key-9876543210-abcdef";
    private const string VerifierKey = "test-separate-verifier-key-0123456789-abcdefgh";
    private const string Sha = "0123456789abcdef0123456789abcdef01234567";
    private const string Text = "DO-164; сдача=" + Sha + "; вердикт=принято";

    [Fact]
    public async Task OriginalEvent_IsSigned_OnlyFromAgentJwt_ReplayAndTamperFail()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__CommandDb", database.ConnectionString);
        Environment.SetEnvironmentVariable("ConnectionStrings__ReadDb", database.ConnectionString);
        Environment.SetEnvironmentVariable("AuthMode", "required");
        Environment.SetEnvironmentVariable("Jwt__SigningKey", Key);
        Environment.SetEnvironmentVariable("Jwt__Issuer", "chat-msg-dev");
        Environment.SetEnvironmentVariable("Jwt__Audience", "chat-messages-dev");
        Environment.SetEnvironmentVariable("DevVerdict__SigningKey", AttestationKey);
        Environment.SetEnvironmentVariable("Jwt__VerifierSigningKey", VerifierKey);
        Environment.SetEnvironmentVariable("Jwt__VerifierAudience", "chat-verdict-dev");
        Environment.SetEnvironmentVariable("Jwt__VerifierIssuer", "chat-verdict-dev");
        Environment.SetEnvironmentVariable("DevVerdict__Enabled", "true");
        using var factory = new TestFactory();
        using var agent = factory.CreateClient();
        using var service = factory.CreateClient();
        agent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("agent", "@AR"));
        service.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("service", "@Board", "verdict-result-only", verifier: true));
        var correlation = Guid.NewGuid();
        var body = new { correlationToken = correlation, product = "Chat", role = "@AR", to = "@DO", text = Text };
        using var sent = await agent.PostAsJsonAsync("/messages/send", body);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        var id = (await sent.Content.ReadFromJsonAsync<SendResult>())!.MessageId;
        var expected = new { messageId = id, product = "Chat", cardId = "DO-164", submissionSha = Sha,
            verdict = "принято", reviewerRole = "@AR", executorRole = "@DO" };
        using (var scope = factory.Services.CreateScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<EventStoreDbContext>()
                .Set<DomainEventEntry>().AsNoTracking().SingleAsync(item => item.Id == id);
            Assert.Contains("|dev-verdict-v1|", row.SubjectName);
            Assert.Equal("IMessages", row.BoundedContext);
            Assert.True(Messages.Storage.DevVerdictAttestation.Verify(row,
                scope.ServiceProvider.GetRequiredService<DigiTFactory.Libraries.SeedWorks.Serialization.IValueObjectSerializer>(),
                AttestationKey, "Chat", "DO-164", Sha, "принято", "@AR", "@DO"),
                $"subject={row.SubjectName}, eventJson={row.ChangedValueObjectsJson}");
        }
        Assert.True(await Matched(service, expected));
        Assert.False(await Matched(service, new { messageId = Guid.NewGuid(), product = "Chat", cardId = "DO-164",
            submissionSha = Sha, verdict = "принято", reviewerRole = "@AR", executorRole = "@DO" }));
        Assert.False(await Matched(service, new { messageId = id, product = "Chat", cardId = "DO-164",
            submissionSha = Sha, verdict = "доработка", reviewerRole = "@AR", executorRole = "@DO" }));
        Assert.Equal(HttpStatusCode.Forbidden, (await service.GetAsync("/messages/recent")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await service.GetAsync("/messages/inbox?role=%40DO&product=Chat")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await service.PostAsJsonAsync("/messages/send", body)).StatusCode);
        // EventStore exact-ID verification does not depend on the asynchronous read projection.
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<Messages.Storage.ReadDbContext>()
                .Database.ExecuteSqlInterpolatedAsync($"DELETE FROM \"ReadModel\".messages WHERE \"Id\" = {id}");
        }
        Assert.True(await Matched(service, expected));
        using (var replay = await agent.PostAsJsonAsync("/messages/send", body))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(id, (await replay.Content.ReadFromJsonAsync<SendResult>())!.MessageId);
        }
        using (var changed = await agent.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = correlation, product = "Chat", role = "@AR", to = "@DO",
            text = "DO-164; сдача=" + new string('f', 40) + "; вердикт=доработка"
        }))
        {
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
            Assert.Equal(id, (await changed.Content.ReadFromJsonAsync<SendResult>())!.MessageId);
            Assert.False(await Matched(service, new { messageId = id, product = "Chat", cardId = "DO-164",
                submissionSha = new string('f', 40), verdict = "доработка", reviewerRole = "@AR", executorRole = "@DO" }));
            Assert.True(await Matched(service, expected));
        }
        using var wrong = factory.CreateClient();
        wrong.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("agent", "@BE"));
        Assert.Equal(HttpStatusCode.Forbidden, (await wrong.PostAsJsonAsync("/messages/send", body)).StatusCode);
        using (var foreignReplay = await wrong.PostAsJsonAsync("/messages/send", new
        { correlationToken = correlation, product = "Chat", role = "@BE", to = "@DO", text = Text }))
        {
            Assert.Equal(HttpStatusCode.OK, foreignReplay.StatusCode);
            Assert.Equal(id, (await foreignReplay.Content.ReadFromJsonAsync<SendResult>())!.MessageId);
            Assert.False(await Matched(service, new { messageId = id, product = "Chat", cardId = "DO-164",
                submissionSha = Sha, verdict = "принято", reviewerRole = "@BE", executorRole = "@DO" }));
            Assert.True(await Matched(service, expected));
        }
        using (var scope = factory.Services.CreateScope())
        {
            var events = scope.ServiceProvider.GetRequiredService<EventStoreDbContext>();
            var row = await events.Set<DomainEventEntry>().SingleAsync(item => item.Id == id);
            Assert.Contains("|dev-verdict-v1|", row.SubjectName);
            Assert.Equal("IMessages", row.BoundedContext);
            Assert.True(Messages.Storage.DevVerdictAttestation.Verify(row,
                scope.ServiceProvider.GetRequiredService<DigiTFactory.Libraries.SeedWorks.Serialization.IValueObjectSerializer>(),
                AttestationKey, "Chat", "DO-164", Sha, "принято", "@AR", "@DO"),
                $"subject={row.SubjectName}, eventJson={row.ChangedValueObjectsJson}");
            Assert.Equal(1, await events.Set<DomainEventEntry>().CountAsync(item => item.Id == id));
            var originalJson = row.ChangedValueObjectsJson;
            Assert.Contains(Sha, originalJson);
            row.ChangedValueObjectsJson = originalJson.Replace(Sha, new string('f', 40), StringComparison.Ordinal);
            await events.SaveChangesAsync();
            Assert.False(await Matched(service, expected));
            row.ChangedValueObjectsJson = originalJson;
            await events.SaveChangesAsync();
            Assert.True(await Matched(service, expected));
            var alteredId = Guid.NewGuid();
            Assert.Equal(1, await events.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Commands\".\"DomainEvents\" SET \"Id\" = {alteredId} WHERE \"Id\" = {id}"));
            Assert.False(await Matched(service, new { messageId = alteredId, product = "Chat", cardId = "DO-164",
                submissionSha = Sha, verdict = "принято", reviewerRole = "@AR", executorRole = "@DO" }));
            Assert.Equal(1, await events.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Commands\".\"DomainEvents\" SET \"Id\" = {id} WHERE \"Id\" = {alteredId}"));
            Assert.True(await Matched(service, expected));
            var savedSignature = row.SubjectName;
            var savedResult = row.Result;
            row.Result = "Failure"; // changing durable signed event metadata invalidates HMAC
            await events.SaveChangesAsync();
            Assert.False(await Matched(service, expected));
            row.Result = savedResult;
            row.SubjectName = savedSignature;
            await events.SaveChangesAsync();
            row.SubjectName = "@AR"; // simulate old unsigned event
            await events.SaveChangesAsync();
        }
        Assert.False(await Matched(service, expected));
        using (var scope = factory.Services.CreateScope())
        {
            var events = scope.ServiceProvider.GetRequiredService<EventStoreDbContext>();
            var row = await events.Set<DomainEventEntry>().SingleAsync(item => item.Id == id);
            row.SubjectName = "@AR|dev-verdict-v1|@DO|" + new string('0', 64); // invalid MAC
            await events.SaveChangesAsync();
        }
        Assert.False(await Matched(service, expected));
    }

    [Fact]
    public async Task Anonymous_BadKind_AndLegacyEvent_DenyVerification()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__CommandDb", database.ConnectionString);
        Environment.SetEnvironmentVariable("ConnectionStrings__ReadDb", database.ConnectionString);
        Environment.SetEnvironmentVariable("AuthMode", "required");
        Environment.SetEnvironmentVariable("Jwt__SigningKey", Key);
        Environment.SetEnvironmentVariable("Jwt__Issuer", "chat-msg-dev");
        Environment.SetEnvironmentVariable("Jwt__Audience", "chat-messages-dev");
        Environment.SetEnvironmentVariable("DevVerdict__SigningKey", AttestationKey);
        Environment.SetEnvironmentVariable("Jwt__VerifierSigningKey", VerifierKey);
        Environment.SetEnvironmentVariable("Jwt__VerifierAudience", "chat-verdict-dev");
        Environment.SetEnvironmentVariable("Jwt__VerifierIssuer", "chat-verdict-dev");
        Environment.SetEnvironmentVariable("DevVerdict__Enabled", "true");
        using var factory = new TestFactory();
        using var client = factory.CreateClient();
        var body = new { correlationToken = Guid.NewGuid(), product = "Chat", role = "@AR", to = "@DO", text = Text };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/messages/send", body)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("service", "@AR"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/messages/send", body)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("agent", "@AR"));
        using var sent = await client.PostAsJsonAsync("/messages/send", body);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        var id = (await sent.Content.ReadFromJsonAsync<SendResult>())!.MessageId;
        var expected = new { messageId = id, product = "Chat", cardId = "DO-164", submissionSha = Sha,
            verdict = "принято", reviewerRole = "@AR", executorRole = "@DO" };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/messages/board-verdict/verify", expected)).StatusCode);
        using var verifier = factory.CreateClient();
        verifier.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("service", "@Board", "verdict-result-only", verifier: true));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt(null, "@AR"));
        var legacyBody = new { correlationToken = Guid.NewGuid(), product = "Chat", role = "@AR", to = "@DO", text = Text };
        using var legacySend = await client.PostAsJsonAsync("/messages/send", legacyBody);
        Assert.Equal(HttpStatusCode.OK, legacySend.StatusCode);
        var legacyId = (await legacySend.Content.ReadFromJsonAsync<SendResult>())!.MessageId;
        var legacyExpected = new { messageId = legacyId, product = "Chat", cardId = "DO-164",
            submissionSha = Sha, verdict = "принято", reviewerRole = "@AR", executorRole = "@DO" };
        Assert.False(await Matched(verifier, legacyExpected));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("agent", "@AR"));
        using (var replay = await client.PostAsJsonAsync("/messages/send", legacyBody))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal(legacyId, (await replay.Content.ReadFromJsonAsync<SendResult>())!.MessageId);
        }
        Assert.False(await Matched(verifier, legacyExpected));
        using (var scope = factory.Services.CreateScope())
        {
            var events = scope.ServiceProvider.GetRequiredService<EventStoreDbContext>();
            Assert.Equal("@AR", (await events.Set<DomainEventEntry>().AsNoTracking()
                .SingleAsync(item => item.Id == legacyId)).SubjectName);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await verifier.GetAsync("/messages/search")).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("agent", "@BE"));
        using var unapproved = await client.PostAsJsonAsync("/messages/send", new
        { correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to = "@DO", text = Text });
        Assert.Equal(HttpStatusCode.OK, unapproved.StatusCode);
        var unapprovedId = (await unapproved.Content.ReadFromJsonAsync<SendResult>())!.MessageId;
        Assert.False(await Matched(verifier, new { messageId = unapprovedId, product = "Chat", cardId = "DO-164",
            submissionSha = Sha, verdict = "принято", reviewerRole = "@BE", executorRole = "@DO" }));
        Assert.False(await Matched(verifier, new { messageId = unapprovedId, product = "Chat", cardId = "DO-164",
            submissionSha = Sha, verdict = "принято", reviewerRole = "@BE", executorRole = "@BE" }));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Jwt("agent", "@AR"));
        using var selfReview = await client.PostAsJsonAsync("/messages/send", new
        { correlationToken = Guid.NewGuid(), product = "Chat", role = "@AR", to = "@AR", text = Text });
        Assert.Equal(HttpStatusCode.OK, selfReview.StatusCode);
        var selfId = (await selfReview.Content.ReadFromJsonAsync<SendResult>())!.MessageId;
        Assert.False(await Matched(verifier, new { messageId = selfId, product = "Chat", cardId = "DO-164",
            submissionSha = Sha, verdict = "принято", reviewerRole = "@AR", executorRole = "@AR" }));
        using (var scope = factory.Services.CreateScope())
        {
            var events = scope.ServiceProvider.GetRequiredService<EventStoreDbContext>();
            Assert.Equal("@AR", (await events.Set<DomainEventEntry>().AsNoTracking()
                .SingleAsync(item => item.Id == selfId)).SubjectName);
            Assert.Equal("@BE", (await events.Set<DomainEventEntry>().AsNoTracking()
                .SingleAsync(item => item.Id == unapprovedId)).SubjectName);
        }
    }

    private static async Task<bool> Matched(HttpClient client, object body)
    {
        using var response = await client.PostAsJsonAsync("/messages/board-verdict/verify", body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<VerifyResult>();
        Assert.DoesNotContain("сдача", await response.Content.ReadAsStringAsync());
        return json!.Matched;
    }

    private static string Jwt(string? kind, string role, string? scope = null, bool verifier = false)
    {
        var claims = new List<Claim> { new("product", "Chat"), new("role", role) };
        if (kind is not null) claims.Add(new Claim("kind", kind));
        if (scope is not null) claims.Add(new Claim("scope", scope));
        var token = new JwtSecurityToken(verifier ? "chat-verdict-dev" : "chat-msg-dev", verifier ? "chat-verdict-dev" : "chat-messages-dev", claims,
            DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(15),
            new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(verifier ? VerifierKey : Key)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed record SendResult(bool Success, Guid MessageId);
    private sealed record VerifyResult(bool Matched);

    private sealed class TestFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IAccessVerdictClient>();
                services.AddSingleton<IAccessVerdictClient>(new PermitAccess());
            });
        }
    }

    private sealed class PermitAccess : IAccessVerdictClient
    {
        public Task<AccessVerdict> CanReadAsync(string p, string r, string t, CancellationToken c)
            => Task.FromResult(new AccessVerdict(true));
        public Task<AccessVerdict> CanWriteAsync(string p, string r, string t, CancellationToken c)
            => Task.FromResult(new AccessVerdict(true));
    }
}
