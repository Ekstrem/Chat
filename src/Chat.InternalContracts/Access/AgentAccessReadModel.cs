using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.InternalContracts.Access;

/// <summary>Материализованное представление всех прав одного агента.</summary>
public sealed class AgentAccessReadModel : IReadModel<IAccessControl>
{
    /// <summary>Детерминированный идентификатор пары (product, role).</summary>
    public Guid Id { get; set; }

    public string Product { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    public List<AccessTargetReadModel> WriteTargets { get; set; } = new();

    public List<AccessTargetReadModel> ReadTargets { get; set; } = new();

    public List<DelegationReadModel> Delegations { get; set; } = new();

    public List<string> Managers { get; set; } = new();

    /// <summary>Версия последнего применённого события для идемпотентной проекции.</summary>
    public long Version { get; set; }
}

/// <summary>Цель доступа в MV agent_access.</summary>
public sealed class AccessTargetReadModel
{
    public string Target { get; set; } = string.Empty;

    public long GrantedAt { get; set; }

    public long ExpiresAt { get; set; }

    public long? RevokedAt { get; set; }

    public ThrottleReadModel? Throttle { get; set; }
}

/// <summary>Эксплуатационные ограничения цели доступа.</summary>
public sealed class ThrottleReadModel
{
    public int MaxPerHour { get; set; }

    public int MaxPerWindow { get; set; }

    public long WindowMs { get; set; }

    public string EscalationRole { get; set; } = string.Empty;
}

/// <summary>Делегация в MV agent_access; делегатом является корень read model.</summary>
public sealed class DelegationReadModel
{
    public string Delegator { get; set; } = string.Empty;

    public TopicKind TopicKind { get; set; }

    public string TopicId { get; set; } = string.Empty;

    public string TopicProduct { get; set; } = string.Empty;

    public long ExpiresAt { get; set; }

    public long? RevokedAt { get; set; }

    public string? RevokedBy { get; set; }
}
