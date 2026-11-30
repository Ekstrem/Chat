using Chat.Domain;
using Chat.Domain.Abstraction;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.Serialization;

namespace Chat.DomainServices;

/// <summary>Преобразование доменного события в запись журнала Event Store.</summary>
public static class DomainEventEntryFactory
{
    /// <summary>Создать запись Event Store из результата агрегата.</summary>
    public static DomainEventEntry Create(
        AggregateResult<IChat, IChatAnemicModel> value,
        IValueObjectSerializer serializer)
        => Create(value.Event, serializer);

    /// <summary>Создать запись Event Store из опубликованного доменного события.</summary>
    public static DomainEventEntry Create(
        IDomainEvent<IChat> domainEvent,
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
                new Dictionary<string, DigiTFactory.Libraries.SeedWorks.TacticalPatterns.IValueObject>(
                    domainEvent.ChangedValueObjects)),
            Result = domainEvent.Result.ToString(),
            CreatedAt = DateTime.UtcNow
        };
}