using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Abstraction;

/// <summary>Цели, которые агент может читать.</summary>
public interface IReadAccess : IValueObject
{
    IReadOnlyList<IAccessTarget> Targets { get; }
}
