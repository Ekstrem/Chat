using Agents.InternalContracts;

namespace Agents.Storage;

/// <summary>Durable registry log BC-Agents: стабильный eventId + монотонный sequence + JSON payload.</summary>
public sealed class RegistryEventEntry
{
    public Guid Id { get; set; }
    public long Sequence { get; set; }
    public AgentRegistryEvent Payload { get; set; } = new();
}
