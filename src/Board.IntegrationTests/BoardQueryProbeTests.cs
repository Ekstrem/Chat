using System.Net;
using System.Text;
using System.Text.Json;
using Board.QueryProbe;
using Xunit;

namespace Board.IntegrationTests;

public sealed class BoardQueryProbeTests
{
    [Fact]
    public async Task RunAsync_WhenListsHaveMultiplePages_ShouldPrintBothCompleteQueues()
    {
        var calls = new List<string>();
        var token = Token();
        using var client = Client(request =>
        {
            var path = request.RequestUri!.PathAndQuery;
            calls.Add(path);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(token, request.Headers.Authorization?.Parameter);
            Assert.Contains("limit=100", path, StringComparison.Ordinal);
            if (path.Contains("cursor=actions-next", StringComparison.Ordinal))
                return Page(cards: Cards(1, 100), total: 101);
            if (path.Contains("my-actions", StringComparison.Ordinal))
                return Page(cards: Cards(100, 0), total: 101, cursor: "actions-next");
            if (path.Contains("cursor=cards-next", StringComparison.Ordinal))
                return Page(cards: Cards(1, 100), total: 101);
            return Page(cards: Cards(100, 0), total: 101, cursor: "cards-next");
        });
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var result = await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE", token,
            output, errors, CancellationToken.None);
        Assert.Equal(0, result);
        Assert.Equal(4, calls.Count);
        Assert.Contains("my-actions?limit=100", calls[0], StringComparison.Ordinal);
        Assert.Contains("my-actions?limit=100&cursor=actions-next", calls[1], StringComparison.Ordinal);
        Assert.Contains("cards?limit=100", calls[2], StringComparison.Ordinal);
        Assert.Contains("cards?limit=100&cursor=cards-next", calls[3], StringComparison.Ordinal);
        Assert.Contains("freshness=fresh", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("commitSha=abc123", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("cardId=BE-100 status=ToDo sourcePath=cards/BE-100.md nextRole=@BE nextAction=Execute",
            output.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, errors.ToString());
    }

    [Fact]
    public async Task RunAsync_WhenTodoIsFree_ShouldSeparateItAndRequireSourcePriorityCheck()
    {
        var own = new object[]
        {
            new { cardId = "BE-002", status = "В работе", sourcePath = "cards/BE-002.md",
                nextRole = "@BE", nextAction = "Исполнить" }
        };
        var overview = new object[]
        {
            new { cardId = "DO-161", status = "ToDo", sourcePath = "cards/DO-161.md",
                nextRole = (string?)null, nextAction = "Доступна к взятию" },
            own[0]
        };
        using var client = Client(request => request.RequestUri!.AbsolutePath.EndsWith("/cards", StringComparison.Ordinal)
            ? Page(overview, 2) : Page(own, 1));
        using var output = new StringWriter();
        using var errors = new StringWriter();
        Assert.Equal(0, await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE", Token(),
            output, errors, CancellationToken.None));
        var text = output.ToString();
        var personalEnd = text.IndexOf("cards: freshness=", StringComparison.Ordinal);
        Assert.True(personalEnd > 0);
        Assert.DoesNotContain("DO-161", text[..personalEnd], StringComparison.Ordinal);
        Assert.Contains("available-to-claim (not assigned; ToDo):", text, StringComparison.Ordinal);
        Assert.Contains("priority=not-indexed; open source cards/DO-161.md at commitSha=abc123 before claiming", text, StringComparison.Ordinal);
        Assert.Contains("overview-other (not your personal queue):", text, StringComparison.Ordinal);
        Assert.Equal(string.Empty, errors.ToString());
    }

    [Fact]
    public async Task RunAsync_WhenRoleIsUnassigned_ShouldShowExternalPauseAndMissingOwnerDiagnostics()
    {
        var overview = new object[]
        {
            new { cardId = "BE-001", status = "В паузе", sourcePath = "cards/BE-001.md",
                nextRole = (string?)null, nextAction = "Разблокировать",
                diagnostic = "Внешнее условие, роль не назначена", unblockCondition = "Ожидаем внешний API" },
            new { cardId = "BE-002", status = "На проверке", sourcePath = "cards/BE-002.md",
                nextRole = (string?)null, nextAction = "Уточнить владельца",
                diagnostic = "Владелец не установлен", unblockCondition = (string?)null }
        };
        using var client = Client(request => request.RequestUri!.AbsolutePath.EndsWith("/cards", StringComparison.Ordinal)
            ? Page(overview, 2) : Page([], 0));
        using var output = new StringWriter();
        using var errors = new StringWriter();
        Assert.Equal(0, await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE", Token(),
            output, errors, CancellationToken.None));
        Assert.Contains("my-actions: freshness=fresh", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("unblockCondition=Ожидаем внешний API", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("diagnostic=Внешнее условие, роль не назначена", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("diagnostic=Владелец не установлен", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, errors.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authorization")]
    [InlineData(HttpStatusCode.Forbidden, "authorization")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "unavailable")]
    [InlineData(HttpStatusCode.Conflict, "retry")]
    public async Task RunAsync_WhenHttpFails_ShouldNotReportNoWork(HttpStatusCode status, string message)
    {
        using var client = Client(_ => new HttpResponseMessage(status));
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var result = await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE", Token(),
            output, errors, CancellationToken.None);
        Assert.NotEqual(0, result);
        Assert.Equal(string.Empty, output.ToString());
        Assert.Contains(message, errors.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_WhenSnapshotIsStale_ShouldFailClosedEvenIfEmpty()
    {
        using var client = Client(_ => Page(cards: [], total: 0, freshness: "stale"));
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var result = await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE", Token(),
            output, errors, CancellationToken.None);
        Assert.NotEqual(0, result);
        Assert.Contains("STALE", errors.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, output.ToString());
    }

    [Fact]
    public async Task RunAsync_WhenGenerationChangesOnNextPage_ShouldNotPrintPartialQueue()
    {
        using var client = Client(request => request.RequestUri!.Query.Contains("cursor=", StringComparison.Ordinal)
            ? Page(cards: Cards(1, 100), total: 101, generation: 2)
            : Page(cards: Cards(100, 0), total: 101, cursor: "next"));
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var result = await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE", Token(),
            output, errors, CancellationToken.None);
        Assert.NotEqual(0, result);
        Assert.Contains("generation changed", errors.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, output.ToString());
    }

    [Fact]
    public async Task RunAsync_WhenGenerationChangesBetweenQueues_ShouldFailClosed()
    {
        using var client = Client(request => request.RequestUri!.AbsolutePath.EndsWith("/cards", StringComparison.Ordinal)
            ? Page([], 0, generation: 2)
            : Page([], 0));
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var result = await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE", Token(),
            output, errors, CancellationToken.None);
        Assert.NotEqual(0, result);
        Assert.Contains("generation changed", errors.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, output.ToString());
    }

    [Theory]
    [InlineData("service", "Chat", "@BE")]
    [InlineData("agent", "XDiary", "@BE")]
    [InlineData("agent", "Chat", "@AR")]
    public async Task RunAsync_WhenIdentityMismatches_ShouldNotSendRequest(string kind, string product, string role)
    {
        var calls = 0;
        using var client = Client(_ => { calls++; return Page([], 0); });
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var result = await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE", Token(kind, product, role),
            output, errors, CancellationToken.None);
        Assert.NotEqual(0, result);
        Assert.Equal(0, calls);
        Assert.Equal(string.Empty, output.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-jwt")]
    public async Task RunAsync_WhenTokenIsMissingOrMalformed_ShouldNotSendRequest(string token)
    {
        var calls = 0;
        using var client = Client(_ => { calls++; return Page([], 0); });
        using var output = new StringWriter();
        using var errors = new StringWriter();
        Assert.NotEqual(0, await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE", token,
            output, errors, CancellationToken.None));
        Assert.Equal(0, calls);
        Assert.DoesNotContain(token.Length > 0 ? token : "impossible-token", errors.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("unknown", "NO_EVIDENCE")]
    [InlineData("stale", "FETCH_FAILED")]
    public async Task RunAsync_ExternalSyncNotProven_ShouldShowCardsAndWarnWithoutSuccess(
        string state, string reasonCode)
    {
        var sync = ExternalSync(state, reasonCode);
        var overview = new object[]
        {
            new { cardId = "BE-001", status = "В работе", sourcePath = "cards/BE-001.md",
                nextRole = "@BE", nextAction = "Исполнить" }
        };
        using var client = Client(request => request.RequestUri!.AbsolutePath.EndsWith("/cards", StringComparison.Ordinal)
            ? Page(overview, 1, externalSync: sync) : Page([], 0, externalSync: sync));
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var result = await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE", Token(),
            output, errors, CancellationToken.None);
        Assert.NotEqual(0, result);
        Assert.Contains("cardId=BE-001", output.ToString(), StringComparison.Ordinal);
        Assert.Contains($"externalSync state={state} reasonCode={reasonCode}", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("WARNING: external origin freshness is not proven", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("use Chat fallback", errors.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_ExternalSyncMatched_ShouldReportLastSuccessNotCurrentOrigin()
    {
        using var client = Client(_ => Page([], 0, externalSync: ExternalSync("matched", "MATCHED_LAST_SUCCESS")));
        using var output = new StringWriter();
        using var errors = new StringWriter();
        Assert.Equal(0, await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE", Token(),
            output, errors, CancellationToken.None));
        Assert.Contains("lastSuccessSha=abc123", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("ageSeconds=20", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("current origin freshness is not independently proven", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("origin is fresh", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, errors.ToString());
    }

    [Fact]
    public async Task RunAsync_WhenExternalEvidenceChangesBetweenQueues_ShouldNotPrintMixedSnapshots()
    {
        using var client = Client(request => request.RequestUri!.AbsolutePath.EndsWith("/cards", StringComparison.Ordinal)
            ? Page([], 0, externalSync: ExternalSync("stale", "FETCH_FAILED"))
            : Page([], 0, externalSync: ExternalSync("matched", "MATCHED_LAST_SUCCESS")));
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var result = await BoardQueryProbeRunner.RunAsync(client, "Chat", "@BE", Token(),
            output, errors, CancellationToken.None);
        Assert.NotEqual(0, result);
        Assert.Equal(string.Empty, output.ToString());
        Assert.Contains("external fetch evidence changed", errors.ToString(), StringComparison.Ordinal);
    }

    private static object ExternalSync(string state, string reasonCode) => new
    {
        configuredRef = "main",
        lastSuccess = new { @ref = "main", sha = "abc123", atUtc = "2026-12-01T10:00:00Z" },
        lastAttempt = new { atUtc = "2026-12-01T10:00:00Z", result = "ok", errorCode = (string?)null },
        observedAtUtc = "2026-12-01T10:00:20Z", state, reasonCode, ageSeconds = 20.0
    };

    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new FakeHandler(respond)) { BaseAddress = new Uri("https://board.example/") };

    private static HttpResponseMessage Page(object[] cards, int total, string? cursor = null,
        string freshness = "fresh", long generation = 1, object? externalSync = null)
    {
        var payload = new
        {
            snapshot = new { generation, commitSha = "abc123", rulesVersion = "v1",
                publishedAt = "2026-12-01T10:00:00Z", lastCheckedAt = "2026-12-01T10:00:00Z", freshness,
                externalSync },
            items = cards, total, nextCursor = cursor
        };
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
    }

    private static object[] Cards(int count, int start) => Enumerable.Range(start, count)
        .Select(index => (object)new { cardId = $"BE-{index:000}", status = "ToDo",
            sourcePath = $"cards/BE-{index:000}.md", nextRole = "@BE", nextAction = "Execute" })
        .ToArray();

    private static string Token(string kind = "agent", string product = "Chat", string role = "@BE")
    {
        static string Encode(object payload) => Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return Encode(new { alg = "HS256", typ = "JWT" }) + "."
            + Encode(new { kind, product, role, exp = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds() })
            + ".signature";
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
