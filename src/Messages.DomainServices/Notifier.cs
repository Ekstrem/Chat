using Messages.Domain;
using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Reactive;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.DomainServices;

/// <summary>
/// Декоратор агрегата: проксирует бизнес-методы и рассылает их результат подписчикам
/// через <see cref="IObservable{T}"/>.
/// </summary>
internal sealed class Notifier :
    DomainEventNotifier<IMessages, IMessagesAggregate>,
    IMessagesAggregate,
    IObservable<AggregateResult<IMessages, IMessagesAnemicModel>>
{
    private readonly IMessagesAggregate _aggregate;
    private readonly List<IObserver<AggregateResult<IMessages, IMessagesAnemicModel>>> _observers = new();

    private Notifier(IMessagesAggregate aggregate)
        : base(aggregate)
        => _aggregate = aggregate;

    public static Notifier Create(IMessagesAggregate aggregate) => new(aggregate);

    IDisposable IObservable<AggregateResult<IMessages, IMessagesAnemicModel>>.Subscribe(
        IObserver<AggregateResult<IMessages, IMessagesAnemicModel>> observer)
        => Unsubscriber<AggregateResult<IMessages, IMessagesAnemicModel>>.Subscribe(_observers, observer);

    public Guid Id => _aggregate.Id;

    public long Version => _aggregate.Version;

    public string CommandName => _aggregate.CommandName;

    public string SubjectName => _aggregate.SubjectName;

    public Guid CorrelationToken => _aggregate.CorrelationToken;

    public IDictionary<string, IValueObject> Invariants => _aggregate.Invariants;

    public IDictionary<string, IValueObject> GetValueObjects() => _aggregate.GetValueObjects();

    public AggregateResult<IMessages, IMessagesAnemicModel> SendMessage(
        ICommandToAggregate command,
        string product,
        string role,
        string to,
        string text,
        IEnumerable<Guid>? attachments,
        Guid? replyTo,
        IReadOnlyDictionary<string, string>? extendedFields)
        => Notify(_aggregate.SendMessage(command, product, role, to, text, attachments, replyTo, extendedFields));

    public AggregateResult<IMessages, IMessagesAnemicModel> AddAttachment(ICommandToAggregate command, Guid attachmentId)
        => Notify(_aggregate.AddAttachment(command, attachmentId));

    public AggregateResult<IMessages, IMessagesAnemicModel> ReadMessage(ICommandToAggregate command, string addressee)
        => Notify(_aggregate.ReadMessage(command, addressee));

    private AggregateResult<IMessages, IMessagesAnemicModel> Notify(AggregateResult<IMessages, IMessagesAnemicModel> result)
    {
        foreach (var observer in _observers)
        {
            observer.OnNext(result);
        }

        return result;
    }
}
