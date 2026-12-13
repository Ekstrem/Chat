using AccessControl.Domain;
using AccessControl.Domain.Abstraction;
using AccessControl.InternalContracts.Observability;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using Microsoft.Extensions.Logging;

namespace AccessControl.DomainServices;

/// <summary>Публикует AgentAccess в шину и завершает completion после durable-publish.</summary>
internal sealed class AccessControlBusAdapter :
    IObserver<AggregateResult<IAccessControl, IAgentAccessAnemicModel>>
{
    private readonly IEventBus _eventBus;
    private readonly ILogger<AccessControlBusAdapter> _logger;
    private TaskCompletionSource? _completion;

    public AccessControlBusAdapter(IEventBus eventBus, ILogger<AccessControlBusAdapter> logger)
    {
        _eventBus = eventBus;
        _logger = logger;
    }

    public void UseCompletion(TaskCompletionSource completion) => _completion = completion;

    public void OnCompleted() { }

    public void OnError(Exception error)
        => _logger.LogError(error, "Ошибка в потоке результатов агрегата AgentAccess.");

    public void OnNext(AggregateResult<IAccessControl, IAgentAccessAnemicModel> value)
    {
        if (value.Result is not (DomainOperationResultEnum.Success or DomainOperationResultEnum.WithWarnings))
        {
            _completion?.TrySetResult();
            return;
        }

        // Доменный no-op не создаёт факт и не записывается в Event Store.
        if (value.Event.ChangedValueObjects.Count == 0)
        {
            _completion?.TrySetResult();
            return;
        }

        _ = PublishAsync(value.Event, _completion);
    }

    private async Task PublishAsync(
        IDomainEvent<IAccessControl> domainEvent,
        TaskCompletionSource? completion)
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
                "Не удалось опубликовать событие {CommandName} AgentAccess {AggregateId}.",
                domainEvent.Command.CommandName,
                domainEvent.Id);
            completion?.TrySetException(exception);
        }
    }
}
