using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Reactive;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.DomainServices.Agents;

/// <summary>Прокси агрегата Agent, рассылающий результат бизнес-операции наблюдателям.</summary>
internal sealed class AgentsNotifier :
    DomainEventNotifier<IAgents, IAgentsAggregate>,
    IAgentsAggregate,
    IObservable<AggregateResult<IAgents, IAgentAnemicModel>>
{
    private readonly IAgentsAggregate _aggregate;
    private readonly List<IObserver<AggregateResult<IAgents, IAgentAnemicModel>>> _observers = new();

    private AgentsNotifier(IAgentsAggregate aggregate) : base(aggregate) => _aggregate = aggregate;

    public static AgentsNotifier Create(IAgentsAggregate aggregate) => new(aggregate);

    IDisposable IObservable<AggregateResult<IAgents, IAgentAnemicModel>>.Subscribe(
        IObserver<AggregateResult<IAgents, IAgentAnemicModel>> observer)
        => Unsubscriber<AggregateResult<IAgents, IAgentAnemicModel>>.Subscribe(_observers, observer);

    public Guid Id => _aggregate.Id;

    public long Version => _aggregate.Version;

    public string CommandName => _aggregate.CommandName;

    public string SubjectName => _aggregate.SubjectName;

    public Guid CorrelationToken => _aggregate.CorrelationToken;

    public IDictionary<string, IValueObject> Invariants => _aggregate.Invariants;

    public IDictionary<string, IValueObject> GetValueObjects() => _aggregate.GetValueObjects();

    public AggregateResult<IAgents, IAgentAnemicModel> RegisterSession(
        ICommandToAggregate command,
        string product,
        string role,
        string sessionId)
        => Notify(_aggregate.RegisterSession(command, product, role, sessionId));

    public AggregateResult<IAgents, IAgentAnemicModel> DeregisterSession(ICommandToAggregate command)
        => Notify(_aggregate.DeregisterSession(command));

    public AggregateResult<IAgents, IAgentAnemicModel> RemoveAgent(ICommandToAggregate command)
        => Notify(_aggregate.RemoveAgent(command));

    private AggregateResult<IAgents, IAgentAnemicModel> Notify(
        AggregateResult<IAgents, IAgentAnemicModel> result)
    {
        foreach (var observer in _observers)
        {
            observer.OnNext(result);
        }

        return result;
    }
}
