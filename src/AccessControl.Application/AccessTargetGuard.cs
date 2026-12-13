using AccessControl.Domain.Implementation;

namespace AccessControl.Application;

/// <summary>Синтаксис цели отделён от права: 400 — чинить запрос, 403 — запрашивать grant.</summary>
public static class AccessTargetGuard
{
    public static bool IsValid(string target)
        => AgentAccessIdentity.IsAgentTarget(target) || AgentAccessIdentity.IsProduct(target);
}
