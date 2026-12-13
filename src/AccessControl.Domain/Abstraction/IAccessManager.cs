using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Abstraction;

/// <summary>Роль, управляющая правами агента.</summary>
public interface IAccessManager : IValueObject
{
    string ManagerRole { get; }

    long Since { get; }
}
