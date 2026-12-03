using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.InternalContracts.Access;

/// <summary>Append-only факт делегирования или отзыва делегации.</summary>
public sealed class DelegationAuditReadModel : IReadModel<IAccessControl>
{
    /// <summary>Детерминированный ключ факта для идемпотентного upsert.</summary>
    public Guid Id { get; set; }

    public long At { get; set; }

    public string Actor { get; set; } = string.Empty;

    /// <summary>Delegated или Revoked.</summary>
    public string Action { get; set; } = string.Empty;

    public DelegationAuditEntry Delegation { get; set; } = new();
}

/// <summary>Ссылка на делегацию без содержимого темы.</summary>
public sealed class DelegationAuditEntry
{
    public string Delegator { get; set; } = string.Empty;

    public string Delegate { get; set; } = string.Empty;

    public TopicKind TopicKind { get; set; }

    public string TopicId { get; set; } = string.Empty;

    public string TopicProduct { get; set; } = string.Empty;

    public long ExpiresAt { get; set; }

    public long? RevokedAt { get; set; }

    public string? RevokedBy { get; set; }
}
