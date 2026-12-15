using Board.Api;
using Board.Api.Indexing;
using Board.Api.Queries;
using Xunit;

namespace Board.IntegrationTests;

public sealed class BoardExternalSyncReaderTests
{
    [Theory]
    [InlineData("{\"schema\":\"fetch-status-v1\",\"schema\":\"fetch-status-v1\",\"lastSuccess\":null,\"lastAttempt\":null}")]
    [InlineData("{\"schema\":\"fetch-status-v1\",\"lastSuccess\":null,\"lastAttempt\":null}")]
    [InlineData("{\"schema\":\"fetch-status-v1\",\"lastSuccess\":null,\"lastAttempt\":{\"atUtc\":\"2999-01-01T00:00:00Z\",\"result\":\"error\",\"errorCode\":\"fetch_failed\",\"ref\":\"main\"}}")]
    [InlineData("{\"schema\":\"fetch-status-v1\",\"lastSuccess\":null,\"lastAttempt\":{\"atUtc\":true,\"result\":\"error\",\"errorCode\":\"fetch_failed\",\"ref\":\"main\"}}")]
    [InlineData("{\"schema\":\"fetch-status-v1\",\"lastSuccess\":null,\"lastAttempt\":{\"atUtc\":\"2025-01-01T00:00:00Z\",\"result\":\"error\",\"errorCode\":\"https://secret.test\",\"ref\":\"main\"}}")]
    public async Task CorruptStatus_DoesNotFallbackToValidLegacyOrExposeInput(string evidence)
    {
        await using var git = await BoardGitFixture.CreateAsync();
        var sha = await git.CommitAsync();
        await File.WriteAllTextAsync(Path.Combine(git.Root, ".last-fetch-ok"),
            $"{UtcSecond(DateTimeOffset.UtcNow.AddSeconds(-1))} ref=main sha={sha} fetch_rc=0\n");
        await File.WriteAllTextAsync(Path.Combine(git.Root, ".last-fetch-status.json"), evidence);
        var result = await Reader().ReadAsync(new BoardProjectOptions { RepositoryPath = git.Root, Branch = "main", ExternalSyncSourceMode = "fetch-status-v1" },
            sha, CancellationToken.None);
        Assert.Equal("unknown", result.State);
        Assert.Equal("EVIDENCE_INVALID", result.ReasonCode);
        Assert.Null(result.LastSuccess);
        Assert.Null(result.LastAttempt);
        Assert.DoesNotContain("secret", System.Text.Json.JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task SuccessWithoutExactAttemptCorrelation_IsInvalid()
    {
        await using var git = await BoardGitFixture.CreateAsync();
        var sha = await git.CommitAsync();
        var successAt = DateTimeOffset.UtcNow.AddSeconds(-3);
        var attemptAt = successAt.AddSeconds(1);
        await File.WriteAllTextAsync(Path.Combine(git.Root, ".last-fetch-status.json"),
            System.Text.Json.JsonSerializer.Serialize(new
            {
                schema = "fetch-status-v1",
                lastSuccess = new { @ref = "main", sha, atUtc = UtcSecond(successAt) },
                lastAttempt = new { atUtc = UtcSecond(attemptAt), result = "ok", errorCode = (string?)null,
                    @ref = "main", sha }
            }));
        var result = await Reader().ReadAsync(new BoardProjectOptions { RepositoryPath = git.Root, Branch = "main", ExternalSyncSourceMode = "fetch-status-v1" },
            sha, CancellationToken.None);
        Assert.Equal("unknown", result.State);
        Assert.Equal("EVIDENCE_INVALID", result.ReasonCode);
    }

    [Fact]
    public async Task OversizedStatus_IsInvalidRatherThanReadingLegacy()
    {
        await using var git = await BoardGitFixture.CreateAsync();
        var sha = await git.CommitAsync();
        await File.WriteAllTextAsync(Path.Combine(git.Root, ".last-fetch-status.json"),
            new string('x', 16 * 1024 + 1));
        var result = await Reader().ReadAsync(new BoardProjectOptions { RepositoryPath = git.Root, Branch = "main", ExternalSyncSourceMode = "fetch-status-v1" },
            sha, CancellationToken.None);
        Assert.Equal("EVIDENCE_INVALID", result.ReasonCode);
    }

    [Fact]
    public async Task FetchStatusMode_MissingJsonWithValidLegacyMarker_LeavesLastSuccessNull()
    {
        await using var git = await BoardGitFixture.CreateAsync();
        var sha = await git.CommitAsync();
        await File.WriteAllTextAsync(Path.Combine(git.Root, ".last-fetch-ok"),
            $"{UtcSecond(DateTimeOffset.UtcNow.AddSeconds(-1))} ref=main sha={sha} fetch_rc=0\n");
        var result = await Reader().ReadAsync(new BoardProjectOptions
        { RepositoryPath = git.Root, Branch = "main", ExternalSyncSourceMode = "fetch-status-v1" },
            sha, CancellationToken.None);
        Assert.Equal("unknown", result.State);
        Assert.Equal("EVIDENCE_MISSING", result.ReasonCode);
        Assert.Null(result.LastSuccess);
        Assert.Null(result.LastAttempt);
    }

    [Fact]
    public async Task LegacyMarkerMode_WithBothFiles_IgnoresJsonAndHasNoLastAttempt()
    {
        await using var git = await BoardGitFixture.CreateAsync();
        var sha = await git.CommitAsync();
        await File.WriteAllTextAsync(Path.Combine(git.Root, ".last-fetch-ok"),
            $"{UtcSecond(DateTimeOffset.UtcNow.AddSeconds(-1))} ref=main sha={sha} fetch_rc=0\n");
        await File.WriteAllTextAsync(Path.Combine(git.Root, ".last-fetch-status.json"), "not-valid-json");
        var result = await Reader().ReadAsync(new BoardProjectOptions
        { RepositoryPath = git.Root, Branch = "main", ExternalSyncSourceMode = "legacy-marker-only" },
            sha, CancellationToken.None);
        Assert.Equal("unknown", result.State);
        Assert.Equal("LEGACY_SUCCESS_ONLY", result.ReasonCode);
        Assert.Equal(sha, result.LastSuccess!.Sha);
        Assert.Null(result.LastAttempt);
    }

    [Fact]
    public async Task ExistingStatusDirectory_DoesNotFallbackToValidLegacyMarker()
    {
        await using var git = await BoardGitFixture.CreateAsync();
        var sha = await git.CommitAsync();
        await File.WriteAllTextAsync(Path.Combine(git.Root, ".last-fetch-ok"),
            $"{UtcSecond(DateTimeOffset.UtcNow.AddSeconds(-1))} ref=main sha={sha} fetch_rc=0\n");
        Directory.CreateDirectory(Path.Combine(git.Root, ".last-fetch-status.json"));
        var result = await Reader().ReadAsync(new BoardProjectOptions { RepositoryPath = git.Root, Branch = "main", ExternalSyncSourceMode = "fetch-status-v1" },
            sha, CancellationToken.None);
        Assert.Equal("unknown", result.State);
        Assert.Equal("EVIDENCE_INVALID", result.ReasonCode);
        Assert.Null(result.LastSuccess);
        Assert.Null(result.LastAttempt);
    }

    private static string UtcSecond(DateTimeOffset value) => value.UtcDateTime.ToString(
        "yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    private static BoardExternalSyncReader Reader() => new(new GitSnapshotReader(), TimeProvider.System);
}
