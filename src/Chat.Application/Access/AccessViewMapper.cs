using Chat.AccessControl.Domain.Implementation;
using Chat.InternalContracts.Access;

namespace Chat.Application.Access;

/// <summary>Единый маппинг MV Access-Control в публичные DTO.</summary>
internal static class AccessViewMapper
{
    public static RightsView ToRightsView(AgentAccessReadModel row)
        => new()
        {
            Product = row.Product,
            Role = row.Role,
            WriteTargets = row.WriteTargets.Where(target => target.RevokedAt is null && target.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Select(ToTargetView).ToList(),
            ReadTargets = row.ReadTargets.Where(target => target.RevokedAt is null && target.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Select(ToTargetView).ToList(),
            Managers = row.Managers.ToList()
        };

    public static DelegationView ToDelegationView(DelegationReadModel row, string @delegate, long now)
        => new()
        {
            Delegator = row.Delegator,
            Delegate = @delegate,
            TopicKind = row.TopicKind,
            TopicId = row.TopicId,
            TopicProduct = row.TopicProduct,
            ExpiresAt = row.ExpiresAt,
            RevokedAt = row.RevokedAt,
            Expired = row.ExpiresAt <= now
        };

    public static AuditView ToAuditView(DelegationAuditReadModel row)
        => new()
        {
            At = row.At,
            Actor = row.Actor,
            Action = row.Action,
            Delegation = row.Delegation
        };

    public static string AgentName(string product, string role)
        => AgentAccessIdentity.Format(AgentAccessRoot.CreateInstance(product, role));

    private static AccessTargetView ToTargetView(AccessTargetReadModel target)
        => new()
        {
            Target = target.Target,
            GrantedAt = target.GrantedAt,
            ExpiresAt = target.ExpiresAt,
            Throttle = target.Throttle is null
                ? null
                : new ThrottleView
                {
                    MaxPerHour = target.Throttle.MaxPerHour,
                    MaxPerWindow = target.Throttle.MaxPerWindow,
                    WindowMs = target.Throttle.WindowMs,
                    EscalationRole = target.Throttle.EscalationRole
                }
        };
}
