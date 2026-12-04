using System.Collections.Concurrent;
using Chat.Agents.Domain;
using Chat.InternalContracts.Agents;
using Chat.InternalContracts.Observability;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Chat.Storage.Agents;

/// <summary>Incremental-проектор доменных событий Agent в MV agents.</summary>
public sealed class AgentEventHandler : IDomainEventHandler<IAgents>, IObserver<IDomainEvent<IAgents>>
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AgentEventHandler> _logger;
    private readonly ConcurrentDictionary<Guid, Task> _pending = new();

    public AgentEventHandler(IServiceScopeFactory scopeFactory, ILogger<AgentEventHandler> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public void OnCompleted() { }

    public void OnError(Exception error)
        => _logger.LogError(error, "Ошибка в потоке доменных событий Agents.");

    public void OnNext(IDomainEvent<IAgents> domainEvent)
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

    /// <summary>Дождаться запущенных проекций при graceful shutdown и в тестах.</summary>
    public Task WaitForIdleAsync() => Task.WhenAll(_pending.Values);

    public async Task ProjectAsync(IDomainEvent<IAgents> domainEvent)
    {
        var stage = "start";
        using var measurement = DependencyMetrics.StartConsumer(domainEvent.Command.CommandName, "agents.projection");
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var provider = scope.ServiceProvider;
            var reader = provider.GetRequiredService<IReadRepository<IAgents, AgentReadModel>>();
            var writer = provider.GetRequiredService<AgentProjectionWriter>();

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
            var row = AgentProjectionWriter.Build(
                domainEvent.Id,
                version,
                domainEvent.ChangedValueObjects,
                existing);
            stage = "upsert";
            await writer.UpsertAsync(row, CancellationToken.None).ConfigureAwait(false);
            measurement.Success();
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Не удалось спроецировать событие {CommandName} агента {AggregateId} на этапе {Stage}.",
                domainEvent.Command.CommandName,
                domainEvent.Id,
                stage);
            throw;
        }
    }

    private async Task ProjectSafelyAsync(IDomainEvent<IAgents> domainEvent)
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
