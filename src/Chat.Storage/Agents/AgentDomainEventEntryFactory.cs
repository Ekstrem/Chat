using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Storage.Agents;

/// <summary>Преобразование доменного события Agent в запись общего Event Store.</summary>
public static class AgentDomainEventEntryFactory
{
    public static DomainEventEntry Create(
        AggregateResult<IAgents, IAgentAnemicModel> value,
        IValueObjectSerializer serializer)
        => Create(value.Event, serializer);

    public static DomainEventEntry Create(
        IDomainEvent<IAgents> domainEvent,
        IValueObjectSerializer serializer)
        => new()
        {
            Id = domainEvent.Id,
            Version = domainEvent.Command.Version,
            CorrelationToken = domainEvent.CorrelationToken,
            BoundedContext = domainEvent.ContextName,
            CommandName = domainEvent.Command.CommandName,
            SubjectName = domainEvent.Command.SubjectName,
            ChangedValueObjectsJson = serializer.Serialize(
                new Dictionary<string, IValueObject>(domainEvent.ChangedValueObjects)),
            Result = domainEvent.Result.ToString(),
            CreatedAt = DateTime.UtcNow
        };
}
