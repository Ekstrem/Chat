using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Abstraction;

/// <summary>Корень AgentAccess: плоская идентичность агента (product, role).</summary>
public interface IAgentAccessRoot : IAggregateRoot<IAccessControl>
{
    string Product { get; }

    string Role { get; }
}
