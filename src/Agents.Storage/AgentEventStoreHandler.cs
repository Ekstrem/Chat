using Agents.Domain;
using Agents.Domain.Abstraction;
using Agents.InternalContracts;
using Agents.InternalContracts.Observability;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.SeedWorks.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Agents.Storage;

/// <summary>Durable-подписчик шины: сохраняет событие Agent, затем registry-событие ADR-005.</summary>
public sealed class AgentEventStoreHandler : IAsyncDomainEventHandler<IAgents>
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AgentsValueObjectSerializer _serializer;
    private readonly ILogger<AgentEventStoreHandler> _logger;

    public AgentEventStoreHandler(
        IServiceScopeFactory scopeFactory,
        AgentsValueObjectSerializer serializer,
        ILogger<AgentEventStoreHandler> logger)
    {
        _scopeFactory = scopeFactory;
        _serializer = serializer;
        _logger = logger;
    }

    public async Task HandleAsync(IDomainEvent<IAgents> domainEvent)
    {
        _logger.LogInformation(
            "Agent event received: command={CommandName} id={AggregateId} keys={Keys}",
            domainEvent.Command.CommandName,
            domainEvent.Id,
            string.Join(",", domainEvent.ChangedValueObjects.Keys));

        using var measurement = DependencyMetrics.StartConsumer(domainEvent.Command.CommandName, "agents.event-store");
        using var scope = _scopeFactory.CreateScope();
        var eventStore = scope.ServiceProvider
            .GetRequiredService<IEventStoreRepository<IAgents, IAgentAnemicModel>>();
        var entry = AgentDomainEventEntryFactory.Create(domainEvent, _serializer);
        await eventStore.SaveEventAsync(entry, CancellationToken.None).ConfigureAwait(false);

        var registry = scope.ServiceProvider.GetRequiredService<RegistryEventLog>();
        AgentRegistryEvent? registryEvent;
        if (string.Equals(domainEvent.Command.CommandName, "RegisterSession", StringComparison.Ordinal)
            && domainEvent.ChangedValueObjects.ContainsKey("SessionBinding"))
        {
            // DTF diff существующего агрегата не включает Root. Резервирование
            // записано до команды и доступно даже пока MV ещё не спроецирована.
            string? product = null;
            if (!domainEvent.ChangedValueObjects.ContainsKey("Root")
                && domainEvent.ChangedValueObjects["SessionBinding"] is ISessionBinding binding)
            {
                product = await registry.FindProductByReservedSessionAsync(
                    domainEvent.Command.SubjectName, binding.SessionId, CancellationToken.None)
                    .ConfigureAwait(false);
                product ??= await registry.FindProductByAgentIdAsync(domainEvent.Id, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            registryEvent = RegistryEventFactory.FromDomain(domainEvent, product);
        }
        else if (string.Equals(domainEvent.Command.CommandName, "DeregisterSession", StringComparison.Ordinal))
        {
            var product = await registry.FindProductByAgentIdAsync(domainEvent.Id, CancellationToken.None)
                .ConfigureAwait(false);
            registryEvent = string.IsNullOrWhiteSpace(product)
                ? null
                : RegistryEventFactory.FromDeregister(domainEvent, product);
        }
        else registryEvent = null;
        if (registryEvent is null)
        {
            _logger.LogWarning(
                "registry skip: reason=cmd-or-root-mismatch command={CommandName} keys={Keys}",
                domainEvent.Command.CommandName,
                string.Join(",", domainEvent.ChangedValueObjects.Keys));
        }
        else
        {
            await registry.AppendAsync(registryEvent, CancellationToken.None).ConfigureAwait(false);
        }
        measurement.Success();
    }
}
