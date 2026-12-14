using AccessControl.Domain;
using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using AccessControl.InternalContracts;

namespace AccessControl.Application;

/// <summary>Чистая deny-by-default политика над MV agent_access.</summary>
internal static class AccessVerdictEvaluator
{
    public static VerdictView Evaluate(
        bool write,
        AgentAccessReadModel? access,
        string product,
        string role,
        string target,
        TopicKind? topicKind,
        string? topicId,
        string? topicProduct,
        int currentHourCount,
        int currentWindowCount,
        long now,
        bool requireExactDevGrant = false)
    {
        var isAgentTarget = AgentAccessIdentity.TryParseAgentTarget(target, out var targetProduct, out var targetRole);
        if (!isAgentTarget && !AgentAccessIdentity.IsProduct(target))
        {
            return Deny("target: ожидается @роль@product или product, без пробелов");
        }

        if (!isAgentTarget)
        {
            targetProduct = target;
            targetRole = string.Empty;
        }

        // Изолированный dev-запрос не наследует same-product allow, product-grant или делегацию.
        if (requireExactDevGrant)
        {
            if (!write || !string.Equals(product, "Chat", StringComparison.Ordinal)
                || !string.Equals(role, "@AR", StringComparison.Ordinal)
                || !string.Equals(target, "@DO@Chat", StringComparison.Ordinal))
            {
                return Deny("dev grant: неверная цель");
            }

            var preciseGrant = access?.WriteTargets.FirstOrDefault(candidate =>
                string.Equals(candidate.Target, "@DO@Chat", StringComparison.Ordinal)
                && candidate.RevokedAt is null && candidate.ExpiresAt > now);
            return preciseGrant is null
                ? Deny("dev grant: нет активного точечного права")
                : EvaluateActiveGrant(preciseGrant, currentHourCount, currentWindowCount);
        }

        if (string.Equals(product, targetProduct, StringComparison.OrdinalIgnoreCase))
        {
            return Allow("внутри product коммуникация свободна");
        }

        var subject = AccessViewMapper.AgentName(product, role);
        if (isAgentTarget && AgentAccessPolicy.IsLmToLm(subject, target))
        {
            return Allow("LM↔LM — мета-канал координации");
        }

        // Координатор читает ленты любых product, но не чужие инбоксы.
        if (!write && !isAgentTarget && AgentAccessIdentity.IsLm(subject))
        {
            return Allow("LM читает ленту product без пометки прочтения");
        }

        var matchingTargets = access is null
            ? Array.Empty<AccessTargetReadModel>()
            : (write ? access.WriteTargets : access.ReadTargets)
                .Where(candidate => GrantMatches(write, candidate.Target, target, targetProduct, isAgentTarget))
                .OrderByDescending(candidate => string.Equals(candidate.Target, target, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        var activeGrant = matchingTargets.FirstOrDefault(candidate =>
            candidate.RevokedAt is null && candidate.ExpiresAt > now);
        if (activeGrant is not null)
        {
            return EvaluateActiveGrant(activeGrant, currentHourCount, currentWindowCount);
        }

        var delegationVerdict = EvaluateDelegation(access, target, topicKind, topicId, topicProduct, now);
        if (delegationVerdict is not null)
        {
            return delegationVerdict;
        }

        if (matchingTargets.Any(candidate => candidate.RevokedAt is null && candidate.ExpiresAt <= now))
        {
            return Deny("право истекло");
        }

        return matchingTargets.Any(candidate => candidate.RevokedAt is not null)
            ? Deny(write ? "право записи отозвано" : "право чтения отозвано")
            : Deny(write ? "нет права на адресат" : "нет права на чтение цели");
    }

    private static VerdictView EvaluateActiveGrant(
        AccessTargetReadModel activeGrant, int currentHourCount, int currentWindowCount)
    {
        var throttle = activeGrant.Throttle;
        if (throttle is not null
            && (Math.Max(0, currentHourCount) >= throttle.MaxPerHour
                || Math.Max(0, currentWindowCount) >= throttle.MaxPerWindow))
        {
            return new VerdictView
            {
                Allowed = false,
                Reason = "превышен лимит цели (throttle)",
                EscalationRole = throttle.EscalationRole
            };
        }

        return Allow("активный grant");
    }

    private static VerdictView? EvaluateDelegation(
        AgentAccessReadModel? access,
        string target,
        TopicKind? topicKind,
        string? topicId,
        string? topicProduct,
        long now)
    {
        if (access is null
            || !topicKind.HasValue
            || string.IsNullOrWhiteSpace(topicId)
            || string.IsNullOrWhiteSpace(topicProduct)
            || !AgentAccessIdentity.IsAgentTarget(target))
        {
            return null;
        }

        var delegation = access.Delegations.FirstOrDefault(candidate =>
            candidate.TopicKind == topicKind.Value
            && string.Equals(candidate.TopicId, topicId, StringComparison.Ordinal)
            && string.Equals(candidate.TopicProduct, topicProduct, StringComparison.OrdinalIgnoreCase)
            && AgentAccessIdentity.SameAgent(candidate.Delegator, target));
        if (delegation is null)
        {
            return null;
        }

        if (delegation.RevokedAt is not null)
        {
            return Deny("делегация отозвана");
        }

        return delegation.ExpiresAt <= now
            ? Deny("делегация истекла")
            : Allow("активная делегация темы");
    }

    private static bool GrantMatches(
        bool write,
        string grantedTarget,
        string requestedTarget,
        string requestedProduct,
        bool isAgentTarget)
    {
        if (string.Equals(grantedTarget, requestedTarget, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Product-grant на запись покрывает все роли product. Для чтения product-grant
        // открывает только ленту и никогда не раскрывает чужой инбокс.
        return write
               && isAgentTarget
               && AgentAccessIdentity.IsProduct(grantedTarget)
               && string.Equals(grantedTarget, requestedProduct, StringComparison.OrdinalIgnoreCase);
    }

    private static VerdictView Allow(string reason) => new() { Allowed = true, Reason = reason };

    private static VerdictView Deny(string reason) => new() { Allowed = false, Reason = reason };
}
