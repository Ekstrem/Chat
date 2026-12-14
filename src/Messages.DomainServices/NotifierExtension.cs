using Messages.Domain;
using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Result;

namespace Messages.DomainServices;

/// <summary>Расширения декорирования агрегата наблюдателями.</summary>
internal static class NotifierExtension
{
    /// <summary>Обернуть агрегат в <see cref="Notifier"/> и подписать наблюдателей.</summary>
    public static Notifier PipeNotifierToContract(
        this IMessagesAggregate aggregate,
        IEnumerable<IObserver<AggregateResult<IMessages, IMessagesAnemicModel>>> observers)
    {
        var notifier = Notifier.Create(aggregate);
        foreach (var observer in observers)
        {
            ((IObservable<AggregateResult<IMessages, IMessagesAnemicModel>>)notifier).Subscribe(observer);
        }

        return notifier;
    }
}
