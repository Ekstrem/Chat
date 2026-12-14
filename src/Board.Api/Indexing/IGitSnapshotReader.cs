namespace Board.Api.Indexing;

/// <summary>Только чтение разрешённых git-объектов; внедрение позволяет зафиксировать гонку в тесте.</summary>
public interface IGitSnapshotReader
{
    Task<string> ReadHeadAsync(string repoRoot, string branch, CancellationToken cancellationToken);
    Task<string> ReadCardTextAsync(string repoRoot, string commitSha,
        string relativePath, CancellationToken cancellationToken);
    Task<bool> CommitExistsAsync(string repoRoot, string commitSha, CancellationToken cancellationToken);
}
