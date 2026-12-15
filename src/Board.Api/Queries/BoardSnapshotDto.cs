namespace Board.Api.Queries;

public sealed record BoardSnapshotDto(
    long Generation, string CommitSha, string RulesVersion,
    DateTimeOffset PublishedAt, DateTimeOffset? LastCheckedAt, string Freshness,
    BoardExternalSyncDto? ExternalSync = null);
