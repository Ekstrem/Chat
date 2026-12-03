using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Agents.Domain.Abstraction;

/// <summary>Связь агента с текущей сессией.</summary>
public interface ISessionBinding : IValueObject
{
    /// <summary>Идентификатор сессии.</summary>
    string SessionId { get; }

    /// <summary>Метка регистрации, Unix ms.</summary>
    long RegisteredAt { get; }
}
