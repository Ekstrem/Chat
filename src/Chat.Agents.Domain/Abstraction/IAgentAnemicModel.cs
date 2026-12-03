using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Agents.Domain.Abstraction;

/// <summary>Полное состояние агрегата Agent.</summary>
public interface IAgentAnemicModel : IAnemicModel<IAgents>
{
    /// <summary>Доменная идентичность агента.</summary>
    IAgentRoot Root { get; }

    /// <summary>Текущая связь с сессией; null, когда активной сессии нет.</summary>
    ISessionBinding? SessionBinding { get; }

    /// <summary>Состояние агента: Bound, Unbound или Removed.</summary>
    AgentState State { get; }
}
