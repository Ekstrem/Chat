using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.InternalContracts.Observability;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.SeedWorks.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Chat.Storage.Access;

/// <summary>Durable-подписчик шины: сохраняет событие AgentAccess до завершения completion.</summary>
public sealed class AccessEventStoreHandler : IAsyncDomainEventHandler<IAccessControl>
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AccessValueObjectSerializer _serializer;

    public AccessEventStoreHandler(
        IServiceScopeFactory scopeFactory,
        AccessValueObjectSerializer serializer)
    {
        _scopeFactory = scopeFactory;
        _serializer = serializer;
    }

    public async Task HandleAsync(IDomainEvent<IAccessControl> domainEvent)
    {
        using var measurement = DependencyMetrics.StartConsumer(domainEvent.Command.CommandName, "access.event-store");
        using var scope = _scopeFactory.CreateScope();
        var eventStore = scope.ServiceProvider
            .GetRequiredService<IEventStoreRepository<IAccessControl, IAgentAccessAnemicModel>>();
        var entry = AccessDomainEventEntryFactory.Create(domainEvent, _serializer);
        await eventStore.SaveEventAsync(entry, CancellationToken.None).ConfigureAwait(false);
        measurement.Success();
    }
}
