using Agents.Domain;
using Agents.Domain.Abstraction;
using Agents.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.Events;
using Agents.InternalContracts.Observability;

namespace Agents.Storage;

/// <summary>Register/Deregister → registry-событие ADR-005.</summary>
public static class RegistryEventFactory
{
    public static AgentRegistryEvent? FromDomain(IDomainEvent<IAgents> domainEvent, string? existingProduct = null)
    {
        if (!string.Equals(domainEvent.Command.CommandName, "RegisterSession", StringComparison.Ordinal))
        {
            return null;
        }

        var values = domainEvent.ChangedValueObjects;
        var root = values.TryGetValue("Root", out var rootValue) ? rootValue as IAgentRoot : null;
        // Повторная привязка изменяет только SessionBinding/State: Root не входит в DTF diff.
        var binding = values.TryGetValue("SessionBinding", out var bindingValue)
            ? bindingValue as ISessionBinding
            : null;
        var product = root?.Product ?? existingProduct;
        if (binding is null || string.IsNullOrWhiteSpace(binding.SessionId)
            || string.IsNullOrWhiteSpace(product)) return null;

        return new AgentRegistryEvent
        {
            EventId = DeterministicId.For(
                AgentRegistryEvent.RegisteredType,
                domainEvent.Id.ToString("N"),
                domainEvent.Command.Version.ToString()),
            EventType = AgentRegistryEvent.RegisteredType,
            OccurredAt = domainEvent.Command.Version,
            Version = domainEvent.Command.Version,
            Product = product,
            Role = root?.Role ?? domainEvent.Command.SubjectName,
            SessionId = binding.SessionId,
            RegisteredAt = binding.RegisteredAt,
            CorrelationId = domainEvent.CorrelationToken
        };
    }

    public static AgentRegistryEvent? FromDeregister(IDomainEvent<IAgents> domainEvent, string product)
    {
        if (!string.Equals(domainEvent.Command.CommandName, "DeregisterSession", StringComparison.Ordinal))
        {
            return null;
        }

        return new AgentRegistryEvent
        {
            EventId = DeterministicId.For(
                AgentRegistryEvent.DeregisteredType,
                domainEvent.Id.ToString("N"),
                domainEvent.Command.Version.ToString()),
            EventType = AgentRegistryEvent.DeregisteredType,
            OccurredAt = domainEvent.Command.Version,
            Version = domainEvent.Command.Version,
            Product = product,
            Role = domainEvent.Command.SubjectName,
            CorrelationId = domainEvent.CorrelationToken
        };
    }
}
