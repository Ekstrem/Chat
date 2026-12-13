using Autofac;
using Agents.Domain;
using Agents.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Agents.DomainServices;

/// <summary>Autofac-модуль доменных сервисов BC Agents.</summary>
public sealed class RegisterAgentsDependencies : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        var observer = typeof(IObserver<AggregateResult<IAgents, IAgentAnemicModel>>);

        builder.RegisterType<AgentsAggregateProvider>()
            .As<IAggregateProviderWithCompletion<IAgents, IAgentsAggregate>>()
            .As<IAggregateProvider<IAgents, IAgentsAggregate>>()
            .InstancePerLifetimeScope();

        builder.RegisterType<AgentsBusAdapter>()
            .As(observer)
            .InstancePerLifetimeScope();
    }
}
