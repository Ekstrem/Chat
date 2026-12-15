namespace Board.Api.Queries;

/// <summary>Local evidence comparison only; matched does not assert current remote-origin freshness.</summary>
public sealed record BoardExternalSyncDto(
    string ConfiguredRef, BoardExternalSuccessDto? LastSuccess,
    BoardExternalAttemptDto? LastAttempt, DateTimeOffset ObservedAtUtc,
    string State, string ReasonCode, double? AgeSeconds);
