using Board.Api.Indexing;

namespace Board.IntegrationTests;

/// <summary>Управляемая пауза после чтения HEAD, до завершения долгой сборки.</summary>
internal sealed class BlockingGitReader : IGitSnapshotReader
{
    private readonly GitSnapshotReader _inner = new();
    private readonly bool _fail;
    private readonly TaskCompletionSource<bool> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public BlockingGitReader(bool fail) => _fail = fail;
    public Task Started => _started.Task;
    public void Release() => _release.TrySetResult(true);
    public Task<string> ReadHeadAsync(string repoRoot, string branch, CancellationToken cancellationToken)
        => _inner.ReadHeadAsync(repoRoot, branch, cancellationToken);

    public Task<bool> CommitExistsAsync(string repoRoot, string commitSha, CancellationToken cancellationToken)
        => _inner.CommitExistsAsync(repoRoot, commitSha, cancellationToken);

    public async Task<string> ReadCardTextAsync(string repoRoot, string commitSha,
        string relativePath, CancellationToken cancellationToken)
    {
        _started.TrySetResult(true);
        await _release.Task.WaitAsync(cancellationToken);
        if (_fail) throw new IOException("Simulated old-indexer read failure");
        return await _inner.ReadCardTextAsync(repoRoot, commitSha, relativePath, cancellationToken);
    }
}
