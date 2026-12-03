using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Agents.Domain.Abstraction;

/// <summary>Контракт агрегата Agent: команды связи роли с сессией.</summary>
public interface IAgentsAggregate : IAggregate<IAgents>
{
    /// <summary>Зарегистрировать свою сессию; новая связь заменяет предыдущую.</summary>
    AggregateResult<IAgents, IAgentAnemicModel> RegisterSession(
        ICommandToAggregate command,
        string product,
        string role,
        string sessionId);

    /// <summary>Снять текущую регистрацию сессии.</summary>
    AggregateResult<IAgents, IAgentAnemicModel> DeregisterSession(ICommandToAggregate command);

    /// <summary>Снять роль агента из продукта терминально.</summary>
    AggregateResult<IAgents, IAgentAnemicModel> RemoveAgent(ICommandToAggregate command);
}
