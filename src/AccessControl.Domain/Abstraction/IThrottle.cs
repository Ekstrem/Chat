using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Abstraction;

/// <summary>Эксплуатационные ограничения цели доступа.</summary>
public interface IThrottle : IValueObject
{
    int MaxPerHour { get; }

    int MaxPerWindow { get; }

    long WindowMs { get; }

    string EscalationRole { get; }
}
