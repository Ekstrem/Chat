using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using Chat.Agents.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.DomainServices.Agents;

/// <summary>Full Event Sourcing provider агрегата Agent с durable-completion.</summary>
internal sealed class AgentsAggregateProvider : IAggregateProviderWithCompletion<IAgents, IAgentsAggregate>
{
    private readonly IAnemicModelRepository<IAgents, IAgentAnemicModel> _repository;
    private readonly IReadOnlyList<IObserver<AggregateResult<IAgents, IAgentAnemicModel>>> _observers;

    public AgentsAggregateProvider(
        IAnemicModelRepository<IAgents, IAgentAnemicModel> repository,
        IEnumerable<IObserver<AggregateResult<IAgents, IAgentAnemicModel>>> observers)
    {
        _repository = repository;
        _observers = observers.ToList();
    }

    public IAgentsAggregate GetAggregate(Guid id)
        => throw new NotSupportedException("Используйте GetAggregateWithCompletionAsync: загрузка состояния асинхронная.");

    public IAgentsAggregate GetAggregate(Guid id, long version)
        => throw new NotSupportedException("Используйте GetAggregateWithCompletionAsync: загрузка состояния асинхронная.");

    public async Task<IAgentsAggregate> GetAggregateAsync(Guid id, CancellationToken cancellationToken)
        => (await GetAggregateWithCompletionAsync(id, cancellationToken).ConfigureAwait(false)).Aggregate;

    public async Task<IAgentsAggregate> GetAggregateAsync(
        Guid id,
        long version,
        CancellationToken cancellationToken)
        => (await GetAggregateWithCompletionAsync(id, version, cancellationToken).ConfigureAwait(false)).Aggregate;

    public async Task<(IAgentsAggregate Aggregate, Task Completion)> GetAggregateWithCompletionAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var models = await _repository.GetById(id, cancellationToken).ConfigureAwait(false);
        var model = models is { Count: > 0 }
            ? models[^1]
            : DefaultAnemicModel.Create(id);
        return Decorate(model);
    }

    public async Task<(IAgentsAggregate Aggregate, Task Completion)> GetAggregateWithCompletionAsync(
        Guid id,
        long version,
        CancellationToken cancellationToken)
    {
        var model = await _repository.GetByIdAndVersion(id, version, cancellationToken).ConfigureAwait(false)
                    ?? (IAgentAnemicModel)DefaultAnemicModel.Create(id);
        return Decorate(model);
    }

    private (IAgentsAggregate Aggregate, Task Completion) Decorate(IAgentAnemicModel model)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var busAdapter = _observers.OfType<AgentsBusAdapter>().FirstOrDefault()
                         ?? throw new InvalidOperationException(
                             "AgentsBusAdapter не зарегистрирован как наблюдатель агрегата.");
        busAdapter.UseCompletion(completion);

        var notifier = AgentsNotifier.Create(Aggregate.CreateInstance(model));
        foreach (var observer in _observers)
        {
            ((IObservable<AggregateResult<IAgents, IAgentAnemicModel>>)notifier).Subscribe(observer);
        }

        return (notifier, completion.Task);
    }
}
