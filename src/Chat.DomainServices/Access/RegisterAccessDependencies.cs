using Autofac;
using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.DomainServices.Access;

/// <summary>Autofac-модуль доменных сервисов BC Access-Control.</summary>
public sealed class RegisterAccessDependencies : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        var observer = typeof(IObserver<AggregateResult<IAccessControl, IAgentAccessAnemicModel>>);

        builder.RegisterType<AccessControlAggregateProvider>()
            .As<IAggregateProviderWithCompletion<IAccessControl, IAgentAccessAggregate>>()
            .As<IAggregateProvider<IAccessControl, IAgentAccessAggregate>>()
            .InstancePerLifetimeScope();

        builder.RegisterType<AccessControlBusAdapter>()
            .As(observer)
            .InstancePerLifetimeScope();
    }
}
