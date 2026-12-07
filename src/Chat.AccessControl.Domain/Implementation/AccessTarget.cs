using Chat.AccessControl.Domain.Abstraction;

namespace Chat.AccessControl.Domain.Implementation;

/// <summary>Цель доступа и её текущий отзыв.</summary>
internal sealed record AccessTarget : IAccessTarget
{
    public string Target { get; init; } = string.Empty;

    public long GrantedAt { get; init; }

    public long ExpiresAt { get; init; }

    public long? RevokedAt { get; init; }

    public IThrottle? Throttle { get; init; }

    private AccessTarget() { }

    public static bool TryCreate(
        string? target,
        long grantedAt,
        long expiresAt,
        IThrottle? throttle,
        out IAccessTarget result,
        out string reason)
    {
        result = CreateInstance(target ?? string.Empty, grantedAt, expiresAt, null, throttle);
        reason = string.Empty;
        if (!IsValidTarget(target))
        {
            reason = "target: ожидается @роль@product или product, без пробелов";
            return false;
        }

        if (expiresAt <= grantedAt)
        {
            reason = "AC3: expiresAt обязателен и должен быть больше grantedAt";
            return false;
        }

        if (!global::Chat.AccessControl.Domain.Implementation.Throttle.IsValid(throttle))
        {
            reason = "throttle: лимиты и windowMs должны быть положительными, escalationRole обязателен";
            return false;
        }

        return true;
    }

    public static IAccessTarget CreateInstance(
        string target,
        long grantedAt,
        long expiresAt,
        long? revokedAt,
        IThrottle? throttle)
        => new AccessTarget
        {
            Target = target ?? string.Empty,
            GrantedAt = grantedAt,
            ExpiresAt = expiresAt,
            RevokedAt = revokedAt,
            Throttle = throttle
        };

    public static bool IsValidTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Any(char.IsWhiteSpace))
        {
            return false;
        }

        return target[0] == '@'
            ? AgentAccessIdentity.IsAgentTarget(target)
            : AgentAccessIdentity.IsProduct(target);
    }

    public static bool IsValid(IAccessTarget target)
        => IsValidTarget(target.Target)
           && target.GrantedAt > 0
           && target.ExpiresAt > target.GrantedAt
           && (!target.RevokedAt.HasValue || target.RevokedAt.Value >= target.GrantedAt)
           && global::Chat.AccessControl.Domain.Implementation.Throttle.IsValid(target.Throttle);
}
