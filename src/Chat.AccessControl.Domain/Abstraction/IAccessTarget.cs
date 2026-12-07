using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Abstraction;

/// <summary>Цель доступа в формате чата: @роль@product или product.</summary>
public interface IAccessTarget : IValueObject
{
    string Target { get; }

    long GrantedAt { get; }

    long ExpiresAt { get; }

    long? RevokedAt { get; }

    IThrottle? Throttle { get; }
}
