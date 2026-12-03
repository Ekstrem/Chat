using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Agents.Domain.Abstraction;

/// <summary>Корень агрегата Agent: доменная идентичность (product, role).</summary>
public interface IAgentRoot : IAggregateRoot<IAgents>
{
    /// <summary>Продукт, в котором существует роль.</summary>
    string Product { get; }

    /// <summary>Тег роли агента.</summary>
    string Role { get; }
}
