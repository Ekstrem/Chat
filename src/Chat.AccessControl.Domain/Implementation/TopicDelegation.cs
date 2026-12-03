using Chat.AccessControl.Domain.Abstraction;

namespace Chat.AccessControl.Domain.Implementation;

/// <summary>Временная делегация темы; делегатом является корень агрегата.</summary>
internal sealed record TopicDelegation : ITopicDelegation
{
    public string Delegator { get; init; } = string.Empty;

    public TopicKind TopicKind { get; init; }

    public string TopicId { get; init; } = string.Empty;

    public string TopicProduct { get; init; } = string.Empty;

    public long ExpiresAt { get; init; }

    public long? RevokedAt { get; init; }

    public string? RevokedBy { get; init; }

    private TopicDelegation() { }

    public static ITopicDelegation CreateInstance(
        string delegator,
        TopicKind topicKind,
        string topicId,
        string topicProduct,
        long expiresAt,
        long? revokedAt = null,
        string? revokedBy = null)
        => new TopicDelegation
        {
            Delegator = delegator ?? string.Empty,
            TopicKind = topicKind,
            TopicId = topicId ?? string.Empty,
            TopicProduct = topicProduct ?? string.Empty,
            ExpiresAt = expiresAt,
            RevokedAt = revokedAt,
            RevokedBy = revokedBy
        };

    public static bool SameKey(ITopicDelegation left, ITopicDelegation right)
        => AgentAccessIdentity.SameAgent(left.Delegator, right.Delegator)
           && left.TopicKind == right.TopicKind
           && string.Equals(left.TopicId, right.TopicId, StringComparison.Ordinal)
           && string.Equals(left.TopicProduct, right.TopicProduct, StringComparison.OrdinalIgnoreCase);
}
