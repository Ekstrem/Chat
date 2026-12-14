using Agents.Domain;
using Agents.Domain.Abstraction;
using Agents.InternalContracts.Observability;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.SeedWorks.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Agents.Storage;

/// <summary>Durable-подписчик шины: сохраняет событие Agent до завершения completion.</summary>
public sealed class AgentEventStoreHandler : IAsyncDomainEventHandler<IAgents>
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AgentsValueObjectSerializer _serializer;

    public AgentEventStoreHandler(
        IServiceScopeFactory scopeFactory,
        AgentsValueObjectSerializer serializer)
    {
        _scopeFactory = scopeFactory;
        _serializer = serializer;
    }

    public async Task HandleAsync(IDomainEvent<IAgents> domainEvent)
    {
        using var measurement = DependencyMetrics.StartConsumer(domainEvent.Command.CommandName, "agents.event-store");
        using var scope = _scopeFactory.CreateScope();
        var eventStore = scope.ServiceProvider
            .GetRequiredService<IEventStoreRepository<IAgents, IAgentAnemicModel>>();
        var entry = AgentDomainEventEntryFactory.Create(domainEvent, _serializer);
        await eventStore.SaveEventAsync(entry, CancellationToken.None).ConfigureAwait(false);

        var registry = scope.ServiceProvider.GetRequiredService<RegistryEventLog>();
        var registryEvent = RegistryEventFactory.FromDomain(domainEvent);
        if (registryEvent is null
            && string.Equals(domainEvent.Command.CommandName, "DeregisterSession", StringComparison.Ordinal))
        {
            var product = await registry.FindProductByRoleAsync(domainEvent.Command.SubjectName, CancellationToken.None)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(product))
            {
                registryEvent = RegistryEventFactory.FromDeregister(domainEvent, product);
            }
        }
        if (registryEvent is not null)
        {
            await registry.AppendAsync(registryEvent, CancellationToken.None).ConfigureAwait(false);
        }
        measurement.Success();
    }
}
