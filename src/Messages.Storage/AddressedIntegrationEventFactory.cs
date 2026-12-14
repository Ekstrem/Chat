using Messages.Domain;
using Messages.Domain.Abstraction;
using Messages.Domain.Implementation;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using Messages.InternalContracts;

namespace Messages.Storage;

/// <summary>Domain MessageSent → Published Language chat.message-addressed.v1.</summary>
public static class AddressedIntegrationEventFactory
{
    public static IReadOnlyList<AddressedIntegrationEvent> FromDomain(IDomainEvent<IMessages> domainEvent)
    {
        var values = domainEvent.ChangedValueObjects;
        var root = values.TryGetValue("Root", out var rootValue) ? rootValue as IMessageRoot : null;
        var addressee = values.TryGetValue("To", out var toValue) ? toValue as IAddressee : null;
        if (root is null || addressee is null) return Array.Empty<AddressedIntegrationEvent>();

        return Create(
            domainEvent.Id,
            domainEvent.Command.Version,
            root.Product,
            root.Role,
            domainEvent.Command.CorrelationToken,
            MessageAddressee.Materialize(addressee, root.Product));
    }

    public static IReadOnlyList<AddressedIntegrationEvent> FromEntry(
        DomainEventEntry entry,
        IValueObjectSerializer serializer)
    {
        if (!string.Equals(entry.CommandName, "SendMessage", StringComparison.Ordinal))
            return Array.Empty<AddressedIntegrationEvent>();

        var values = serializer.Deserialize(entry.ChangedValueObjectsJson);
        var root = values.TryGetValue("Root", out var rootValue) ? rootValue as IMessageRoot : null;
        var addressee = values.TryGetValue("To", out var toValue) ? toValue as IAddressee : null;
        if (root is null || addressee is null) return Array.Empty<AddressedIntegrationEvent>();

        return Create(
            entry.Id,
            entry.Version,
            root.Product,
            root.Role,
            entry.CorrelationToken,
            MessageAddressee.Materialize(addressee, root.Product));
    }

    private static IReadOnlyList<AddressedIntegrationEvent> Create(
        Guid messageId,
        long version,
        string product,
        string from,
        Guid correlationToken,
        IEnumerable<IAddresseeItem> addressees)
        => addressees
            .GroupBy(item => (Product: item.Product, Role: item.Role))
            .Select(group => new AddressedIntegrationEvent
            {
                EventId = DeterministicId.For(
                    "chat.message-addressed.v1",
                    messageId.ToString("N"),
                    group.Key.Product,
                    group.Key.Role),
                OccurredAt = version,
                Version = version,
                Product = product,
                MessageId = messageId,
                From = from,
                To = string.Equals(group.Key.Role, "ALL", StringComparison.OrdinalIgnoreCase)
                    ? $"ALL@{group.Key.Product}"
                    : $"{group.Key.Role}@{group.Key.Product}",
                CorrelationId = correlationToken
            })
            .ToList();
}
