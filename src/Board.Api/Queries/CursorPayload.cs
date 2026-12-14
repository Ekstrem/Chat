namespace Board.Api.Queries;

public sealed record CursorPayload(
    long Generation, string Product, string Subject, string Filter, string CardId);
