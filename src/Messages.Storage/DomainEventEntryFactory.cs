using Messages.Domain;
using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.Storage;

/// <summary>Преобразование доменного события в запись Event Store.</summary>
public static class DomainEventEntryFactory
{
    public static DomainEventEntry Create(
        AggregateResult<IMessages, IMessagesAnemicModel> value,
        IValueObjectSerializer serializer)
        => Create(value.Event, serializer);

    public static DomainEventEntry Create(
        IDomainEvent<IMessages> domainEvent,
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
