using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Board.Api.Indexing;
using Board.Api.Queries;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Board.IntegrationTests;

public sealed class BoardExternalSyncTests
{
    [Fact]
    public async Task OptInEvidence_IsPresentOnAllQueries_AndCannotLeakAcrossRolesOrProducts()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("BE-001"),
            "# BE-001 — Work\n**Статус:** В работе\n**Исполнитель:** @BE\n");
        var sha = await git.CommitAsync();
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-001.md" }, externalSyncEnabled: true);
        using var client = factory.CreateClient();
        await PublishAsync(factory);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", "@BE"));
        var missing = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Equal("unknown", missing!.Snapshot.ExternalSync!.State);
        Assert.Equal("EVIDENCE_MISSING", missing.Snapshot.ExternalSync.ReasonCode);
        Assert.Null(missing.Snapshot.ExternalSync.LastAttempt);
        Assert.Equal("fresh", missing.Snapshot.Freshness);

        var at = DateTimeOffset.UtcNow.AddSeconds(-2);
        await WriteStatusAsync(git.Root, sha, at, "ok", null);
        var cards = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        var card = await client.GetFromJsonAsync<BoardItemDto>("/api/boards/Chat/cards/BE-001");
        var actions = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/my-actions");
        foreach (var sync in new[] { cards!.Snapshot.ExternalSync!, card!.Snapshot.ExternalSync!,
                     actions!.Snapshot.ExternalSync! })
        {
            Assert.Equal("matched", sync.State);
            Assert.Equal("REF_AND_SNAPSHOT_MATCH", sync.ReasonCode);
            Assert.Equal("main", sync.ConfiguredRef);
            Assert.Equal(sha, sync.LastSuccess!.Sha);
            Assert.Equal("ok", sync.LastAttempt!.Result);
            Assert.True(sync.AgeSeconds >= 0);
        }
        using var crossProduct = await client.GetAsync("/api/boards/XDiary/cards");
        Assert.Equal(HttpStatusCode.Forbidden, crossProduct.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", "@UNKNOWN"));
        using var crossRole = await client.GetAsync("/api/boards/Chat/cards");
        Assert.Equal(HttpStatusCode.Forbidden, crossRole.StatusCode);
    }

    [Fact]
    public async Task FailedFetchDriftAndRecovery_DoNotAlterLocalFreshnessOrSnapshot()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("BE-001"), "# BE-001 — Work\n**Статус:** ToDo\n");
        var sha = await git.CommitAsync();
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-001.md" }, externalSyncEnabled: true);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", "@BE"));
        await PublishAsync(factory);
        var firstAt = DateTimeOffset.UtcNow.AddSeconds(-3);
        await WriteStatusAsync(git.Root, sha, firstAt, "error", "fetch_failed",
            firstAt.AddSeconds(1));
        var failed = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Equal("stale", failed!.Snapshot.ExternalSync!.State);
        Assert.Equal("FETCH_FAILED", failed.Snapshot.ExternalSync.ReasonCode);
        Assert.Equal(sha, failed.Snapshot.ExternalSync.LastSuccess!.Sha);
        Assert.Equal("fresh", failed.Snapshot.Freshness);
        var generation = failed.Snapshot.Generation;
        await File.WriteAllTextAsync(git.CardPath("BE-001"), "# BE-001 — Changed\n**Статус:** ToDo\n");
        var newSha = await git.CommitAsync();
        await WriteStatusAsync(git.Root, sha, firstAt, "ok", null);
        var drift = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Equal("stale", drift!.Snapshot.ExternalSync!.State);
        Assert.Equal("LOCAL_REF_MISMATCH", drift.Snapshot.ExternalSync.ReasonCode);
        Assert.Equal(generation, drift.Snapshot.Generation);
        var recoveredAt = DateTimeOffset.UtcNow.AddSeconds(-1);
        await WriteStatusAsync(git.Root, newSha, recoveredAt, "ok", null);
        var notPublished = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Equal("SNAPSHOT_MISMATCH", notPublished!.Snapshot.ExternalSync!.ReasonCode);
        await PublishAsync(factory);
        var recovered = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Equal("matched", recovered!.Snapshot.ExternalSync!.State);
        Assert.Equal(newSha, recovered.Snapshot.CommitSha);
    }

    [Fact]
    public async Task InvalidAndLegacyEvidence_FailClosed_AndDisabledProjectRemainsNull()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("BE-001"), "# BE-001 — Work\n**Статус:** ToDo\n");
        var sha = await git.CommitAsync();
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-001.md" }, externalSyncEnabled: true);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", "@BE"));
        await PublishAsync(factory);
        await File.WriteAllTextAsync(Path.Combine(git.Root, ".last-fetch-ok"),
            $"{UtcSecond(DateTimeOffset.UtcNow.AddSeconds(-2))} ref=main sha={sha} fetch_rc=0\n");
        var absentStatus = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Equal("unknown", absentStatus!.Snapshot.ExternalSync!.State);
        Assert.Equal("EVIDENCE_MISSING", absentStatus.Snapshot.ExternalSync.ReasonCode);
        Assert.Null(absentStatus.Snapshot.ExternalSync.LastSuccess);
        Assert.Null(absentStatus.Snapshot.ExternalSync.LastAttempt);
        await File.WriteAllTextAsync(Path.Combine(git.Root, ".last-fetch-status.json"),
            "{\"schema\":\"fetch-status-v1\",\"lastSuccess\":null,\"lastAttempt\":null,\"url\":\"secret\"}");
        var invalid = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Equal("unknown", invalid!.Snapshot.ExternalSync!.State);
        Assert.Equal("EVIDENCE_INVALID", invalid.Snapshot.ExternalSync.ReasonCode);
        Assert.Null(invalid.Snapshot.ExternalSync.LastSuccess);
        // Explicit legacy mode ignores the new file altogether, even when both exist.
        await WriteStatusAsync(git.Root, sha, DateTimeOffset.UtcNow.AddSeconds(-1), "ok", null);
        using (var legacyFactory = new BoardApiFactory(database.ConnectionString, git.Root,
                   new[] { "cards/BE-001.md" }, externalSyncEnabled: true,
                   externalSyncSourceMode: "legacy-marker-only"))
        using (var legacyClient = legacyFactory.CreateClient())
        {
            legacyClient.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
            var legacy = await legacyClient.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
            Assert.Equal("unknown", legacy!.Snapshot.ExternalSync!.State);
            Assert.Equal("LEGACY_SUCCESS_ONLY", legacy.Snapshot.ExternalSync.ReasonCode);
            Assert.Equal(sha, legacy.Snapshot.ExternalSync.LastSuccess!.Sha);
            Assert.Null(legacy.Snapshot.ExternalSync.LastAttempt);
        }
        using var disabled = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-001.md" });
        using var disabledClient = disabled.CreateClient();
        disabledClient.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        var noFeature = await disabledClient.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Null(noFeature!.Snapshot.ExternalSync);
    }

    private static async Task PublishAsync(BoardApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<BoardPublisher>().PublishAsync("Chat", CancellationToken.None);
    }

    private static Task WriteStatusAsync(string root, string sha, DateTimeOffset successAt,
        string result, string? errorCode, DateTimeOffset? attemptAt = null)
        => File.WriteAllTextAsync(Path.Combine(root, ".last-fetch-status.json"),
            JsonSerializer.Serialize(new
            {
                schema = "fetch-status-v1",
                lastSuccess = new { @ref = "main", sha, atUtc = UtcSecond(successAt) },
                lastAttempt = result == "ok"
                    ? (object)new { atUtc = UtcSecond(attemptAt ?? successAt), result, errorCode, @ref = "main", sha }
                    : new { atUtc = UtcSecond(attemptAt ?? successAt), result, errorCode, @ref = "main" }
            }));

    private static string UtcSecond(DateTimeOffset value) => value.UtcDateTime.ToString(
        "yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
}
