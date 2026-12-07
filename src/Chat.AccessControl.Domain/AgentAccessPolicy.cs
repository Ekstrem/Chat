using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;

namespace Chat.AccessControl.Domain;

/// <summary>Чистые проверки активных прав для горячего чтения (AC6) и мета-канала LM (AC7).</summary>
public static class AgentAccessPolicy
{
    public static IReadOnlyList<IAccessTarget> ActiveWriteTargets(IAgentAccessAnemicModel model, long now)
        => model.WriteAccess.Targets
            .Where(target => target.RevokedAt is null && target.ExpiresAt > now)
            .ToArray();

    public static IReadOnlyList<IAccessTarget> ActiveReadTargets(IAgentAccessAnemicModel model, long now)
        => model.ReadAccess.Targets
            .Where(target => target.RevokedAt is null && target.ExpiresAt > now)
            .ToArray();

    public static IReadOnlyList<ITopicDelegation> ActiveDelegations(
        IAgentAccessAnemicModel model,
        long now)
        => model.Delegations
            .Where(delegation => delegation.RevokedAt is null && delegation.ExpiresAt > now)
            .ToArray();

    public static bool IsLmToLm(string subjectName, string target)
        => AgentAccessIdentity.IsLm(subjectName)
           && AgentAccessIdentity.TryParseAgentTarget(target, out _, out var targetRole)
           && string.Equals(targetRole, AgentAccessIdentity.LmRole, StringComparison.OrdinalIgnoreCase);
}
