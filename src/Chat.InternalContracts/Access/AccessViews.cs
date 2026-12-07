using System.Text.Json.Serialization;
using Chat.AccessControl.Domain.Abstraction;

namespace Chat.InternalContracts.Access;

/// <summary>Активные права агента.</summary>
public sealed class RightsView
{
    public string Product { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    public List<AccessTargetView> WriteTargets { get; set; } = new();

    public List<AccessTargetView> ReadTargets { get; set; } = new();

    public List<string> Managers { get; set; } = new();
}

public sealed class AccessTargetView
{
    public string Target { get; set; } = string.Empty;

    public long GrantedAt { get; set; }

    public long ExpiresAt { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ThrottleView? Throttle { get; set; }
}

public sealed class ThrottleView
{
    public int MaxPerHour { get; set; }

    public int MaxPerWindow { get; set; }

    public long WindowMs { get; set; }

    public string EscalationRole { get; set; } = string.Empty;
}

/// <summary>Делегация, выданная агенту или самим агентом.</summary>
public sealed class DelegationView
{
    public string Delegator { get; set; } = string.Empty;

    public string Delegate { get; set; } = string.Empty;

    public TopicKind TopicKind { get; set; }

    public string TopicId { get; set; } = string.Empty;

    public string TopicProduct { get; set; } = string.Empty;

    public long ExpiresAt { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? RevokedAt { get; set; }

    public bool Expired { get; set; }
}

/// <summary>Сухой вердикт адресации или чтения.</summary>
public sealed class VerdictView
{
    public bool Allowed { get; set; }

    public string Reason { get; set; } = string.Empty;

    /// <summary>Координатор для эскалации при превышении throttle.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EscalationRole { get; set; }
}

/// <summary>Факт аудита делегации.</summary>
public sealed class AuditView
{
    public long At { get; set; }

    public string Actor { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;

    public DelegationAuditEntry Delegation { get; set; } = new();
}
