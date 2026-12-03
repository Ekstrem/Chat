using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;

namespace Chat.Storage.Access;

/// <summary>Доменный replay-порт DTF Full Event Sourcing для AgentAccess.</summary>
public sealed class AccessEventStreamRehydrator : IEventStreamRehydrator<IAccessControl, IAgentAccessAnemicModel>
{
    private readonly AccessValueObjectSerializer _serializer;

    public AccessEventStreamRehydrator(AccessValueObjectSerializer serializer) => _serializer = serializer;

    public IReadOnlyList<IAgentAccessAnemicModel> Rehydrate(IReadOnlyList<DomainEventEntry> events)
        => events.Count == 0
            ? Array.Empty<IAgentAccessAnemicModel>()
            : new[] { AccessEventSerializer.Rehydrate(events, _serializer) };
}
