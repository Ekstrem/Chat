using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Abstraction;

/// <summary>Роль, управляющая правами агента.</summary>
public interface IAccessManager : IValueObject
{
    string ManagerRole { get; }

    long Since { get; }
}
