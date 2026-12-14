namespace Board.Api.Indexing;

public sealed record BoardSourceCard(
    string CardId,
    string Title,
    string Status,
    string SourcePath,
    string? NextAction,
    string? NextRole,
    string? BlockReason,
    string? UnblockCondition,
    string? Diagnostic,
    BoardVerdictLink? VerdictLink = null,
    string? SubmissionSha = null);
