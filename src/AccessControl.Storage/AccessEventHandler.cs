using System.Collections.Concurrent;
using AccessControl.Domain;
using AccessControl.InternalContracts;
using AccessControl.InternalContracts.Observability;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AccessControl.Storage;

/// <summary>Incremental-проектор AgentAccess в MV agent_access/delegation_audit.</summary>
public sealed class AccessEventHandler : IDomainEventHandler<IAccessControl>, IObserver<IDomainEvent<IAccessControl>>
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AccessEventHandler> _logger;
    private readonly ConcurrentDictionary<Guid, Task> _pending = new();

    public AccessEventHandler(IServiceScopeFactory scopeFactory, ILogger<AccessEventHandler> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public void OnCompleted() { }

    public void OnError(Exception error)
        => _logger.LogError(error, "Ошибка в потоке доменных событий Access-Control.");

    public void OnNext(IDomainEvent<IAccessControl> domainEvent)
    {
        var id = Guid.NewGuid();
        var projection = ProjectSafelyAsync(domainEvent);
        _pending[id] = projection;
        _ = projection.ContinueWith(
            completed => _pending.TryRemove(id, out _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public Task WaitForIdleAsync() => Task.WhenAll(_pending.Values);

    public async Task ProjectAsync(IDomainEvent<IAccessControl> domainEvent)
    {
        var stage = "start";
        using var measurement = DependencyMetrics.StartConsumer(domainEvent.Command.CommandName, "access.projection");
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var provider = scope.ServiceProvider;
            var reader = provider.GetRequiredService<IReadRepository<IAccessControl, AgentAccessReadModel>>();
            var writer = provider.GetRequiredService<AccessProjectionWriter>();

            stage = "load";
            var version = domainEvent.Command.Version;
            var existing = await reader.GetByIdAsync(domainEvent.Id, CancellationToken.None).ConfigureAwait(false);
            if (existing is not null && existing.Version >= version)
            {
                measurement.Success();
                return;
            }

            if (existing is null && domainEvent.ChangedValueObjects.Count == 0)
            {
                measurement.Success();
                return;
            }

            stage = "build";
            var row = AccessProjectionWriter.Build(
                domainEvent.Id,
                version,
                domainEvent.ChangedValueObjects,
                existing);
            var audit = AccessProjectionWriter.BuildAudit(
                domainEvent.Command.CommandName,
                domainEvent.Command.SubjectName,
                version,
                row,
                existing);
            stage = "atomic-upsert";
            await writer.UpsertAsync(row, audit, CancellationToken.None).ConfigureAwait(false);
            measurement.Success();
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Не удалось спроецировать событие {CommandName} AgentAccess {AggregateId} на этапе {Stage}.",
                domainEvent.Command.CommandName,
                domainEvent.Id,
                stage);
            throw;
        }
    }

    private async Task ProjectSafelyAsync(IDomainEvent<IAccessControl> domainEvent)
    {
        try
        {
            await ProjectAsync(domainEvent).ConfigureAwait(false);
        }
        catch
        {
            // Durable-событие остаётся в Event Store и восстанавливается retry/Rebuild.
        }
    }
}
