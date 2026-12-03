using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Storage.Access;

/// <summary>Преобразование доменного события AgentAccess в запись общего Event Store.</summary>
public static class AccessDomainEventEntryFactory
{
    public static DomainEventEntry Create(
        AggregateResult<IAccessControl, IAgentAccessAnemicModel> value,
        IValueObjectSerializer serializer)
        => Create(value.Event, serializer);

    public static DomainEventEntry Create(
        IDomainEvent<IAccessControl> domainEvent,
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
