using Autofac;
using Messages.Domain;
using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.DomainServices;

/// <summary>Модуль Autofac: регистрация доменных сервисов контекста Chat.</summary>
public sealed class RegisterDependencies : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        // QG-105 требует в одном модуле и провайдера, и наблюдателя результата агрегата.
        var Provider = typeof(AggregateProvider);
        var IObserver = typeof(IObserver<AggregateResult<IMessages, IMessagesAnemicModel>>);

        builder
            .RegisterType(Provider)
            .As<IAggregateProviderWithCompletion<IMessages, IMessagesAggregate>>()
            .As<IAggregateProvider<IMessages, IMessagesAggregate>>()
            .InstancePerLifetimeScope();

        builder
            .RegisterType<BusAdapter>()
            .As(IObserver)
            .InstancePerLifetimeScope();
    }
}
