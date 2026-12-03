using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Abstraction;

/// <summary>Полное состояние агрегата AgentAccess.</summary>
public interface IAgentAccessAnemicModel : IAnemicModel<IAccessControl>
{
    IAgentAccessRoot Root { get; }

    IWriteAccess WriteAccess { get; }

    IReadAccess ReadAccess { get; }

    IReadOnlyList<ITopicDelegation> Delegations { get; }

    IReadOnlyList<IAccessManager> Managers { get; }
}
