namespace Board.Api.Indexing;

public sealed record BoardVerdictLink(Guid MessageId, string SubmissionSha, string Verdict,
    string ReviewerRole, string ExecutorRole);
