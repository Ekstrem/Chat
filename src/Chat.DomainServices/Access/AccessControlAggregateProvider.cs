using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.DomainServices.Access;

/// <summary>Full Event Sourcing provider AgentAccess с durable-completion.</summary>
internal sealed class AccessControlAggregateProvider :
    IAggregateProviderWithCompletion<IAccessControl, IAgentAccessAggregate>
{
    private readonly IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> _repository;
    private readonly IReadOnlyList<IObserver<AggregateResult<IAccessControl, IAgentAccessAnemicModel>>> _observers;

    public AccessControlAggregateProvider(
        IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> repository,
        IEnumerable<IObserver<AggregateResult<IAccessControl, IAgentAccessAnemicModel>>> observers)
    {
        _repository = repository;
        _observers = observers.ToList();
    }

    public IAgentAccessAggregate GetAggregate(Guid id)
        => throw new NotSupportedException("Используйте GetAggregateWithCompletionAsync: загрузка состояния асинхронная.");

    public IAgentAccessAggregate GetAggregate(Guid id, long version)
        => throw new NotSupportedException("Используйте GetAggregateWithCompletionAsync: загрузка состояния асинхронная.");

    public async Task<IAgentAccessAggregate> GetAggregateAsync(Guid id, CancellationToken cancellationToken)
        => (await GetAggregateWithCompletionAsync(id, cancellationToken).ConfigureAwait(false)).Aggregate;

    public async Task<IAgentAccessAggregate> GetAggregateAsync(
        Guid id,
        long version,
        CancellationToken cancellationToken)
        => (await GetAggregateWithCompletionAsync(id, version, cancellationToken).ConfigureAwait(false)).Aggregate;

    public async Task<(IAgentAccessAggregate Aggregate, Task Completion)> GetAggregateWithCompletionAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var models = await _repository.GetById(id, cancellationToken).ConfigureAwait(false);
        var model = models is { Count: > 0 } ? models[^1] : DefaultAnemicModel.Create(id);
        return Decorate(model);
    }

    public async Task<(IAgentAccessAggregate Aggregate, Task Completion)> GetAggregateWithCompletionAsync(
        Guid id,
        long version,
        CancellationToken cancellationToken)
    {
        var model = await _repository.GetByIdAndVersion(id, version, cancellationToken).ConfigureAwait(false)
                    ?? (IAgentAccessAnemicModel)DefaultAnemicModel.Create(id);
        return Decorate(model);
    }

    private (IAgentAccessAggregate Aggregate, Task Completion) Decorate(IAgentAccessAnemicModel model)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var busAdapter = _observers.OfType<AccessControlBusAdapter>().FirstOrDefault()
                         ?? throw new InvalidOperationException(
                             "AccessControlBusAdapter не зарегистрирован как наблюдатель агрегата.");
        busAdapter.UseCompletion(completion);

        var notifier = AccessControlNotifier.Create(Aggregate.CreateInstance(model));
        foreach (var observer in _observers)
        {
            ((IObservable<AggregateResult<IAccessControl, IAgentAccessAnemicModel>>)notifier).Subscribe(observer);
        }

        return (notifier, completion.Task);
    }
}
