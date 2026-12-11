namespace Chat.Agents.Domain.Abstraction;

/// <summary>Атомарная reservation активной sessionId до входа в агрегат.</summary>
public interface IAgentSessionRegistry
{
    Task<AgentSessionReservation> TryReserveAsync(string product, string role, string sessionId, CancellationToken cancellationToken);
    Task RollbackAsync(string product, string role, string sessionId, string? previousSessionId, CancellationToken cancellationToken);
    Task ReleaseAsync(string product, string role, CancellationToken cancellationToken);
}

public sealed record AgentSessionReservation(bool Reserved, string? PreviousSessionId = null);
