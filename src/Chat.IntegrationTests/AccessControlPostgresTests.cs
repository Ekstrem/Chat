using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Chat.Application.Access;
using Chat.InternalContracts.Access;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>BE-003 A-5..A-9: динамические права без смены JWT, на PostgreSQL.</summary>
public sealed class AccessControlPostgresTests
{
    private const string Key = "chat-test-signing-key-32-bytes-minimum";

    [Fact]
    public async Task WriteGrant_When_Revoked_Should_ApplyToNextRequestWithSameToken()
    {
        await using var factory = await PostgresApiFactory.CreateAsync(jwtSigningKey: Key, bypassAuth: false);
        using var lm = Client(factory, "Chat", "@LM");
        using var be = Client(factory, "Chat", "@BE");
        await Grant(lm, "write/grant", "@BE", "@AR@XDiary");
        await WaitRight(be, "@BE", "@AR@XDiary", write: true, present: true);

        using var allowed = await Send(be, "@AR@XDiary");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);

        await Grant(lm, "write/revoke", "@BE", "@AR@XDiary");
        await WaitRight(be, "@BE", "@AR@XDiary", write: true, present: false);
        using var denied = await Send(be, "@AR@XDiary");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task ReadGrantAndThrottle_When_Queried_Should_EnforceScopeAndEscalation()
    {
        await using var factory = await PostgresApiFactory.CreateAsync(jwtSigningKey: Key, bypassAuth: false);
        using var lm = Client(factory, "Chat", "@LM");
        using var be = Client(factory, "Chat", "@BE");
        await Grant(lm, "read/grant", "@BE", "XDiary");
        await WaitRight(be, "@BE", "XDiary", write: false, present: true);
        using var feed = await be.GetAsync("/messages/recent?product=XDiary");
        Assert.Equal(HttpStatusCode.OK, feed.StatusCode);
        await Grant(lm, "read/revoke", "@BE", "XDiary");
        await WaitRight(be, "@BE", "XDiary", write: false, present: false);
        using var deniedFeed = await be.GetAsync("/messages/recent?product=XDiary");
        Assert.Equal(HttpStatusCode.Forbidden, deniedFeed.StatusCode);

        await Grant(lm, "write/grant", "@BE", "@AR@XDiary", new ThrottleRequest(1, 1, 1000, "@LM"));
        await WaitRight(be, "@BE", "@AR@XDiary", write: true, present: true);
        var verdict = await be.GetFromJsonAsync<VerdictView>(
            "/access/can-write?product=Chat&role=%40BE&target=%40AR%40XDiary&currentHourCount=1");
        Assert.False(verdict!.Allowed);
        Assert.Equal("@LM", verdict.EscalationRole);
    }

    [Fact]
    public async Task Delegation_When_ActiveExpiredAndRevoked_Should_ReturnExpectedVerdicts()
    {
        await using var factory = await PostgresApiFactory.CreateAsync(jwtSigningKey: Key, bypassAuth: false);
        using var lm = Client(factory, "Chat", "@LM");
        using var be = Client(factory, "Chat", "@BE");
        using var ar = Client(factory, "XDiary", "@AR");
        await Grant(lm, "write/grant", "@BE", "XDiary");
        await WaitRight(be, "@BE", "XDiary", write: true, present: true);
        var expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60000;
        using var delegated = await be.PostAsJsonAsync("/access/delegations", new
        {
            correlationToken = Guid.NewGuid(), @delegate = "@AR@XDiary", topicKind = 1,
            topicId = "card-1", topicProduct = "XDiary", expiresAt
        });
        Assert.Equal(HttpStatusCode.OK, delegated.StatusCode);

        var active = await WaitDelegationVerdict(ar, expiresAt, now: 0, expected: true);
        Assert.True(active.Allowed);
        var expired = await ar.GetFromJsonAsync<VerdictView>(DelegationPath(expiresAt, expiresAt + 1));
        Assert.False(expired!.Allowed);
        Assert.Contains("истекла", expired.Reason);

        using var revoked = await be.PostAsJsonAsync("/access/delegations/revoke", new
        {
            correlationToken = Guid.NewGuid(), @delegate = "@AR@XDiary", topicKind = 1,
            topicId = "card-1", topicProduct = "XDiary"
        });
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        _ = await WaitDelegationVerdict(ar, expiresAt, now: 0, expected: false);

        using var missingExpiry = await be.PostAsJsonAsync("/access/delegations", new
        {
            correlationToken = Guid.NewGuid(), @delegate = "@AR@XDiary", topicKind = 1,
            topicId = "card-2", topicProduct = "XDiary", expiresAt = 0L
        });
        Assert.Equal(HttpStatusCode.BadRequest, missingExpiry.StatusCode);
    }

    [Fact]
    public async Task Grant_When_MissingOrExpiredDeadline_Should_Reject400AndExpireAccess()
    {
        await using var factory = await PostgresApiFactory.CreateAsync(jwtSigningKey: Key, bypassAuth: false);
        using var lm = Client(factory, "Chat", "@LM");
        using var be = Client(factory, "Chat", "@BE");
        using var missing = await lm.PostAsJsonAsync("/access/write/grant", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = "@BE", target = "@AR@XDiary"
        });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var past = await lm.PostAsJsonAsync("/access/write/grant", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = "@BE", target = "@AR@XDiary",
            expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1
        });
        Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);

        await Grant(lm, "write/grant", "@BE", "@AR@XDiary");
        await WaitRight(be, "@BE", "@AR@XDiary", write: true, present: true);
        var rights = await be.GetFromJsonAsync<RightsView>("/access/rights?product=Chat&role=%40BE");
        Assert.True(rights!.WriteTargets.Single().ExpiresAt > rights.WriteTargets.Single().GrantedAt);

        // Существующий агрегат уже имеет grant и пустой Managers: LM всё равно менеджер.
        await Grant(lm, "write/grant", "@BE", "@DO@XDiary");
        await WaitRight(be, "@BE", "@DO@XDiary", write: true, present: true);

        var expired = await be.GetFromJsonAsync<VerdictView>(
            $"/access/can-write?product=Chat&role=%40BE&target=%40AR%40XDiary&now={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 7200000}");
        Assert.False(expired!.Allowed);
        Assert.Contains("истек", expired.Reason);
    }

    [Fact]
    public async Task GrantRead_WhenWriteExistsForSameTargetAndLmOnExistingAggregate_Should_SucceedOnHttp()
    {
        await using var factory = await PostgresApiFactory.CreateAsync(jwtSigningKey: Key, bypassAuth: false);
        using var lm = Client(factory, "Chat", "@LM");
        using var be = Client(factory, "Chat", "@BE");
        await Grant(lm, "write/grant", "@BE", "XDiary");
        await WaitRight(be, "@BE", "XDiary", write: true, present: true);

        // Существующий агрегат с grant и пустым Managers: LM выдаёт read на ту же цель.
        await Grant(lm, "read/grant", "@BE", "XDiary");
        await WaitRight(be, "@BE", "XDiary", write: false, present: true);

        var rights = await be.GetFromJsonAsync<RightsView>("/access/rights?product=Chat&role=%40BE");
        Assert.Equal("XDiary", Assert.Single(rights!.WriteTargets).Target);
        Assert.Equal("XDiary", Assert.Single(rights.ReadTargets).Target);
        using var feed = await be.GetAsync("/messages/recent?product=XDiary");
        Assert.Equal(HttpStatusCode.OK, feed.StatusCode);

        // Не-LM на существующем агрегате → 403 (G1).
        using var notLm = await be.PostAsJsonAsync("/access/write/grant", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = "@AR", target = "XDiary",
            expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 3600000
        });
        Assert.Equal(HttpStatusCode.Forbidden, notLm.StatusCode);
    }

    [Fact]
    public async Task GrantRead_WhenWriteWasIssuedWithoutExpiryBeforeAc3_Should_SucceedAfterRehydrate()
    {
        // Прод-профиль @DO@Chat (DO 9d9756b0): write записан до контракта срока, ReadAccess пуст.
        await using var factory = await PostgresApiFactory.CreateAsync(jwtSigningKey: Key, bypassAuth: false);
        using var lm = Client(factory, "Chat", "@LM");
        using var be = Client(factory, "Chat", "@BE");
        await SeedLegacyWriteWithoutExpiry(factory, "Chat", "@BE", "XDiary");

        using var granted = await lm.PostAsJsonAsync("/access/read/grant", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = "@BE", target = "XDiary",
            expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 3600000
        });
        Assert.Equal(HttpStatusCode.OK, granted.StatusCode);

        await WaitRight(be, "@BE", "XDiary", write: false, present: true);
        using var feed = await be.GetAsync("/messages/recent?product=XDiary");
        Assert.Equal(HttpStatusCode.OK, feed.StatusCode);

        // Перевыдача legacy write со сроком заменяет запись, копий нет.
        using var reissued = await lm.PostAsJsonAsync("/access/write/grant", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = "@BE", target = "XDiary",
            expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 3600000
        });
        Assert.Equal(HttpStatusCode.OK, reissued.StatusCode);
        await WaitRight(be, "@BE", "XDiary", write: true, present: true);
        var rights = await be.GetFromJsonAsync<RightsView>("/access/rights?product=Chat&role=%40BE");
        Assert.Equal("XDiary", Assert.Single(rights!.WriteTargets).Target);
    }

    [Fact]
    public async Task Grant_WhenLmOfAnotherProduct_Should_Return403OnHttpAndDomain()
    {
        // G-3 (LM 21e196e8): LM@XDiary не управляет правами субъектов в Chat.
        await using var factory = await PostgresApiFactory.CreateAsync(jwtSigningKey: Key, bypassAuth: false);
        using var foreignLm = Client(factory, "XDiary", "@LM");
        using var ownLm = Client(factory, "Chat", "@LM");
        using var be = Client(factory, "Chat", "@BE");
        var expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 3600000;

        using var crossWrite = await foreignLm.PostAsJsonAsync("/access/write/grant", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = "@BE", target = "XDiary", expiresAt
        });
        Assert.Equal(HttpStatusCode.Forbidden, crossWrite.StatusCode);
        using var crossRead = await foreignLm.PostAsJsonAsync("/access/read/grant", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = "@BE", target = "XDiary", expiresAt
        });
        Assert.Equal(HttpStatusCode.Forbidden, crossRead.StatusCode);
        using var crossRights = await foreignLm.GetAsync("/access/rights?product=Chat&role=%40BE");
        Assert.Equal(HttpStatusCode.Forbidden, crossRights.StatusCode);

        // У LM@Chat те же вызовы проходят, право реально выдано.
        using var own = await ownLm.PostAsJsonAsync("/access/read/grant", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = "@BE", target = "XDiary", expiresAt
        });
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        await WaitRight(be, "@BE", "XDiary", write: false, present: true);

        // Явный менеджер (не LM) по-прежнему управляет: PO добавлен владельцем.
        using var owner = Client(factory, "Chat", "@EX");
        using var setManagers = await owner.PostAsJsonAsync("/access/managers", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = "@BE", managers = new[] { "@PO" }
        });
        Assert.Equal(HttpStatusCode.OK, setManagers.StatusCode);
        using var po = Client(factory, "Chat", "@PO");
        // Права @BE читает менеджер своего product (LM@Chat), а не @PO: PO только выдаёт.
        await WaitManagers(ownLm, "@BE", "@PO");
        using var poGrant = await po.PostAsJsonAsync("/access/write/grant", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = "@BE", target = "XDiary", expiresAt
        });
        Assert.Equal(HttpStatusCode.OK, poGrant.StatusCode);
    }

    private static async Task WaitManagers(HttpClient client, string role, string manager)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            RightsView? rights = null;
            try { rights = await client.GetFromJsonAsync<RightsView>(
                $"/access/rights?product=Chat&role={Uri.EscapeDataString(role)}"); }
            catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound) { }
            if (rights?.Managers.Contains(manager) == true) return;
            await TestPolling.DelayAsync(100);
        }
        throw new TimeoutException($"Manager {manager} for {role}");
    }

    private static async Task SeedLegacyWriteWithoutExpiry(
        PostgresApiFactory factory, string product, string role, string target)
    {
        // Событие до контракта AC3: реальный агрегат + официальный сериализатор,
        // из JSON удалено только expiresAt — точный формат прод-события @DO@Chat.
        using var scope = factory.Services.CreateScope();
        var eventStore = scope.ServiceProvider.GetRequiredService<
            DigiTFactory.Libraries.CommandRepository.Postgres.Repositories.IEventStoreRepository<
                Chat.AccessControl.Domain.IAccessControl,
                Chat.AccessControl.Domain.Abstraction.IAgentAccessAnemicModel>>();
        var serializer = scope.ServiceProvider.GetRequiredService<Chat.Storage.Access.AccessValueObjectSerializer>();
        var version = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var aggregateId = Chat.InternalContracts.DeterministicId.For("agent_access", product, role);
        var granted = Chat.AccessControl.Domain.Implementation.Aggregate.CreateInstance(
                Chat.AccessControl.Domain.Implementation.DefaultAnemicModel.Create(aggregateId))
            .GrantWriteAccess(
                DigiTFactory.Libraries.SeedWorks.Events.CommandToAggregate.Commit(
                    Guid.NewGuid(), "GrantWriteAccess", "@LM@Chat", version),
                product,
                role,
                target,
                version + 3_600_000);
        var entry = Chat.Storage.Access.AccessDomainEventEntryFactory.Create(granted, serializer);
        // Формат JsonEnvelope: [{"key":"WriteAccess","type":..,"payload":{"targets":[..]}},..]
        var json = System.Text.Json.Nodes.JsonNode.Parse(entry.ChangedValueObjectsJson)!.AsArray();
        var writeAccess = json.Single(item =>
            string.Equals(item!["key"]?.GetValue<string>(), "WriteAccess", StringComparison.Ordinal));
        foreach (var legacyTarget in writeAccess!["payload"]!["targets"]!.AsArray())
        {
            legacyTarget!.AsObject().Remove("expiresAt");
        }
        entry.ChangedValueObjectsJson = json.ToJsonString();
        await eventStore.SaveEventAsync(entry, CancellationToken.None);

        // На проде MV-строка существует (без срока): сеем и её, как до миграции GrantExpiry.
        using var readScope = factory.Services.CreateScope();
        var readDb = readScope.ServiceProvider.GetRequiredService<Chat.Storage.ReadDbContext>();
        readDb.AgentAccess.Add(new AgentAccessReadModel
        {
            Id = aggregateId,
            Product = product,
            Role = role,
            WriteTargets = { new AccessTargetReadModel { Target = target, GrantedAt = version, ExpiresAt = 0 } },
            Version = version
        });
        await readDb.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task Grant(HttpClient client, string operation, string role, string target, ThrottleRequest? throttle = null)
    {
        using var response = await client.PostAsJsonAsync($"/access/{operation}", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = role, target, throttle,
            expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 3600000
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task WaitRight(HttpClient client, string role, string target, bool write, bool present)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            RightsView? rights = null;
            try { rights = await client.GetFromJsonAsync<RightsView>(
                $"/access/rights?product=Chat&role={Uri.EscapeDataString(role)}"); }
            catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound) { }
            var targets = write ? rights?.WriteTargets : rights?.ReadTargets;
            if (targets?.Any(item => item.Target == target) == present && (present || rights is not null)) return;
            await TestPolling.DelayAsync(100);
        }
        throw new TimeoutException($"Right {role} -> {target}, present={present}");
    }

    private static async Task<VerdictView> WaitDelegationVerdict(HttpClient client, long expiresAt, long now, bool expected)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var verdict = await client.GetFromJsonAsync<VerdictView>(DelegationPath(expiresAt, now));
            if (verdict!.Allowed == expected) return verdict;
            await TestPolling.DelayAsync(100);
        }
        throw new TimeoutException("Delegation verdict timeout");
    }

    private static string DelegationPath(long expiresAt, long now)
        => $"/access/can-write?product=XDiary&role=%40AR&target=%40BE%40Chat&topicKind=Card&topicId=card-1&topicProduct=XDiary&now={now}";

    private static async Task<HttpResponseMessage> Send(HttpClient client, string to)
        => await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to, text = "grant-check",
            attachments = Array.Empty<Guid>(), replyTo = (Guid?)null, extendedFields = new Dictionary<string, string>()
        });

    private static HttpClient Client(PostgresApiFactory factory, string product, string role)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(product, role));
        return client;
    }

    private static string Token(string product, string role)
    {
        var token = new JwtSecurityToken("chat", "chat", new[] { new Claim("product", product), new Claim("role", role) },
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Key)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
