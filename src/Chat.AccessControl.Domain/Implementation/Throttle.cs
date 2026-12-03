using Chat.AccessControl.Domain.Abstraction;

namespace Chat.AccessControl.Domain.Implementation;

/// <summary>Эксплуатационные ограничения цели доступа.</summary>
internal sealed record Throttle : IThrottle
{
    public int MaxPerHour { get; init; }

    public int MaxPerWindow { get; init; }

    public long WindowMs { get; init; }

    public string EscalationRole { get; init; } = string.Empty;

    private Throttle() { }

    public static IThrottle CreateInstance(
        int maxPerHour,
        int maxPerWindow,
        long windowMs,
        string escalationRole)
        => new Throttle
        {
            MaxPerHour = maxPerHour,
            MaxPerWindow = maxPerWindow,
            WindowMs = windowMs,
            EscalationRole = escalationRole ?? string.Empty
        };

    public static bool IsValid(IThrottle? throttle)
        => throttle is null
           || (throttle.MaxPerHour > 0
               && throttle.MaxPerWindow > 0
               && throttle.WindowMs > 0
               && AgentAccessIdentity.IsManagerRole(throttle.EscalationRole));
}
