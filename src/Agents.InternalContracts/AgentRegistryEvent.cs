namespace Agents.InternalContracts;

/// <summary>ADR-005: registry-событие BC-Agents в durable log/SSE.</summary>
public sealed class AgentRegistryEvent
{
    public const string RegisteredType = "chat.agent-registered.v1";
    public const string DeregisteredType = "chat.agent-deregistered.v1";

    public Guid EventId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public long OccurredAt { get; set; }
    public long Version { get; set; }
    public string Product { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public long? RegisteredAt { get; set; }
    public Guid? CorrelationId { get; set; }
}
