namespace Board.Api.Queries;

public sealed record BoardExternalAttemptDto(DateTimeOffset AtUtc, string Result, string? ErrorCode);
