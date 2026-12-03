using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Abstraction;

/// <summary>Временная делегация права на конкретную тему.</summary>
public interface ITopicDelegation : IValueObject
{
    string Delegator { get; }

    TopicKind TopicKind { get; }

    string TopicId { get; }

    string TopicProduct { get; }

    long ExpiresAt { get; }

    long? RevokedAt { get; }

    string? RevokedBy { get; }
}
