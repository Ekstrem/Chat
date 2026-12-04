using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using Chat.InternalContracts.Observability;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using Microsoft.Extensions.Logging;

namespace Chat.DomainServices.Agents;

/// <summary>Публикует результат Agent в шину и завершает completion после durable-publish.</summary>
internal sealed class AgentsBusAdapter : IObserver<AggregateResult<IAgents, IAgentAnemicModel>>
{
    private readonly IEventBus _eventBus;
    private readonly ILogger<AgentsBusAdapter> _logger;
    private TaskCompletionSource? _completion;

    public AgentsBusAdapter(IEventBus eventBus, ILogger<AgentsBusAdapter> logger)
    {
        _eventBus = eventBus;
        _logger = logger;
    }

    public void UseCompletion(TaskCompletionSource completion) => _completion = completion;

    public void OnCompleted() { }

    public void OnError(Exception error)
        => _logger.LogError(error, "Ошибка в потоке результатов агрегата Agent.");

    public void OnNext(AggregateResult<IAgents, IAgentAnemicModel> value)
    {
        if (value.Result is not (DomainOperationResultEnum.Success or DomainOperationResultEnum.WithWarnings))
        {
            _completion?.TrySetResult();
            return;
        }

        // Доменный no-op успешен, но не создаёт нового факта и не должен засорять Event Store.
        if (value.Event.ChangedValueObjects.Count == 0)
        {
            _completion?.TrySetResult();
            return;
        }

        _ = PublishAsync(value.Event, _completion);
    }

    private async Task PublishAsync(IDomainEvent<IAgents> domainEvent, TaskCompletionSource? completion)
    {
        try
        {
            await _eventBus.PublishAsync(domainEvent).ConfigureAwait(false);
            DependencyMetrics.EventBusPublished(domainEvent.Command.CommandName);
            completion?.TrySetResult();
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Не удалось опубликовать событие {CommandName} агента {AggregateId}.",
                domainEvent.Command.CommandName,
                domainEvent.Id);
            completion?.TrySetException(exception);
        }
    }
}
