using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;

namespace Chat.Storage.Agents;

/// <summary>Доменный replay-порт DTF Full Event Sourcing для Agent.</summary>
public sealed class AgentEventStreamRehydrator : IEventStreamRehydrator<IAgents, IAgentAnemicModel>
{
    private readonly AgentsValueObjectSerializer _serializer;

    public AgentEventStreamRehydrator(AgentsValueObjectSerializer serializer) => _serializer = serializer;

    public IReadOnlyList<IAgentAnemicModel> Rehydrate(IReadOnlyList<DomainEventEntry> events)
        => events.Count == 0
            ? Array.Empty<IAgentAnemicModel>()
            : new[] { AgentEventSerializer.Rehydrate(events, _serializer) };
}
