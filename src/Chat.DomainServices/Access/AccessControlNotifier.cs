using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Reactive;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.DomainServices.Access;

/// <summary>Прокси AgentAccess, рассылающий результат каждой доменной операции наблюдателям.</summary>
internal sealed class AccessControlNotifier :
    DomainEventNotifier<IAccessControl, IAgentAccessAggregate>,
    IAgentAccessAggregate,
    IObservable<AggregateResult<IAccessControl, IAgentAccessAnemicModel>>
{
    private readonly IAgentAccessAggregate _aggregate;
    private readonly List<IObserver<AggregateResult<IAccessControl, IAgentAccessAnemicModel>>> _observers = new();

    private AccessControlNotifier(IAgentAccessAggregate aggregate) : base(aggregate) => _aggregate = aggregate;

    public static AccessControlNotifier Create(IAgentAccessAggregate aggregate) => new(aggregate);

    IDisposable IObservable<AggregateResult<IAccessControl, IAgentAccessAnemicModel>>.Subscribe(
        IObserver<AggregateResult<IAccessControl, IAgentAccessAnemicModel>> observer)
        => Unsubscriber<AggregateResult<IAccessControl, IAgentAccessAnemicModel>>.Subscribe(_observers, observer);

    public Guid Id => _aggregate.Id;
    public long Version => _aggregate.Version;
    public string CommandName => _aggregate.CommandName;
    public string SubjectName => _aggregate.SubjectName;
    public Guid CorrelationToken => _aggregate.CorrelationToken;
    public IDictionary<string, IValueObject> Invariants => _aggregate.Invariants;
    public IDictionary<string, IValueObject> GetValueObjects() => _aggregate.GetValueObjects();

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> GrantWriteAccess(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target,
        long expiresAt,
        IThrottle? throttle = null)
        => Notify(_aggregate.GrantWriteAccess(command, subjectProduct, subjectRole, target, expiresAt, throttle));

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> RevokeWriteAccess(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target)
        => Notify(_aggregate.RevokeWriteAccess(command, subjectProduct, subjectRole, target));

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> GrantReadAccess(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target,
        long expiresAt,
        IThrottle? throttle = null)
        => Notify(_aggregate.GrantReadAccess(command, subjectProduct, subjectRole, target, expiresAt, throttle));

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> RevokeReadAccess(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target)
        => Notify(_aggregate.RevokeReadAccess(command, subjectProduct, subjectRole, target));

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> DelegateTopic(
        ICommandToAggregate command,
        string @delegate,
        TopicKind topicKind,
        string topicId,
        string topicProduct,
        long expiresAt)
        => Notify(_aggregate.DelegateTopic(command, @delegate, topicKind, topicId, topicProduct, expiresAt));

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> RevokeDelegation(
        ICommandToAggregate command,
        string @delegate,
        TopicKind topicKind,
        string topicId,
        string topicProduct)
        => Notify(_aggregate.RevokeDelegation(command, @delegate, topicKind, topicId, topicProduct));

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> SetManagers(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        IEnumerable<string> managers)
        => Notify(_aggregate.SetManagers(command, subjectProduct, subjectRole, managers));

    private AggregateResult<IAccessControl, IAgentAccessAnemicModel> Notify(
        AggregateResult<IAccessControl, IAgentAccessAnemicModel> result)
    {
        foreach (var observer in _observers)
        {
            observer.OnNext(result);
        }

        return result;
    }
}
