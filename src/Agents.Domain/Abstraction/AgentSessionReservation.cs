namespace Agents.Domain.Abstraction;

public sealed record AgentSessionReservation(bool Reserved, string? PreviousSessionId = null);
