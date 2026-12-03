using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Abstraction;

/// <summary>Цели, которым агент может писать.</summary>
public interface IWriteAccess : IValueObject
{
    IReadOnlyList<IAccessTarget> Targets { get; }
}
