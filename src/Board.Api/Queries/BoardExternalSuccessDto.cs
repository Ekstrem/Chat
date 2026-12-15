namespace Board.Api.Queries;

public sealed record BoardExternalSuccessDto(string Ref, string Sha, DateTimeOffset AtUtc);
