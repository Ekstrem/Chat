using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using Chat.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.Events;

namespace Chat.Storage.Agents;

/// <summary>Agent register/deregister → chat.agent-registered.v1 / chat.agent-deregistered.v1.</summary>
public static class AgentIntegrationEventFactory
{
    public const string RegisteredType = "chat.agent-registered.v1";
    public const string DeregisteredType = "chat.agent-deregistered.v1";

    public static IReadOnlyList<AddressedIntegrationEvent> FromDomain(IDomainEvent<IAgents> domainEvent)
    {
        var command = domainEvent.Command.CommandName;
        var type = command switch
        {
            "RegisterSession" => RegisteredType,
            _ => null
        };
        if (type is null) return Array.Empty<AddressedIntegrationEvent>();

        var values = domainEvent.ChangedValueObjects;
        var root = values.TryGetValue("Root", out var rootValue) ? rootValue as IAgentRoot : null;
        if (root is null) return Array.Empty<AddressedIntegrationEvent>();
        values.TryGetValue("SessionBinding", out var bindingValue);

        return new[]
        {
            new AddressedIntegrationEvent
            {
                EventId = DeterministicId.For(type, domainEvent.Id.ToString("N"), domainEvent.Command.Version.ToString()),
                EventType = type,
                OccurredAt = domainEvent.Command.Version,
                Version = domainEvent.Command.Version,
                Product = root.Product,
                CorrelationId = domainEvent.CorrelationToken,
                Role = root.Role,
                SessionId = (bindingValue as ISessionBinding)?.SessionId,
                RegisteredAt = (bindingValue as ISessionBinding)?.RegisteredAt
            }
        };
    }

    /// <summary>Deregister не несёт Root в changed VO: product восстанавливается из log по роли.</summary>
    public static IReadOnlyList<AddressedIntegrationEvent> FromDeregister(
        IDomainEvent<IAgents> domainEvent,
        string product)
    {
        if (!string.Equals(domainEvent.Command.CommandName, "DeregisterSession", StringComparison.Ordinal))
            return Array.Empty<AddressedIntegrationEvent>();

        return new[]
        {
            new AddressedIntegrationEvent
            {
                EventId = DeterministicId.For(
                    DeregisteredType, domainEvent.Id.ToString("N"), domainEvent.Command.Version.ToString()),
                EventType = DeregisteredType,
                OccurredAt = domainEvent.Command.Version,
                Version = domainEvent.Command.Version,
                Product = product,
                CorrelationId = domainEvent.CorrelationToken,
                Role = domainEvent.Command.SubjectName
            }
        };
    }
}
