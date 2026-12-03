using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Abstraction;

/// <summary>Цели, которые агент может читать.</summary>
public interface IReadAccess : IValueObject
{
    IReadOnlyList<IAccessTarget> Targets { get; }
}
