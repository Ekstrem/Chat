using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using Chat.InternalContracts.Observability;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.SeedWorks.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Chat.Storage.Agents;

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
        var integrationLog = scope.ServiceProvider.GetRequiredService<IntegrationEventLog>();
        await integrationLog.AppendAgentEventAsync(domainEvent, CancellationToken.None).ConfigureAwait(false);
        measurement.Success();
    }
}
