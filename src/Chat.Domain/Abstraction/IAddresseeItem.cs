using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Domain.Abstraction;

/// <summary>Адресат: product получателя и его роль.</summary>
public interface IAddresseeItem : IValueObject
{
    string Product { get; }
    string Role { get; }
}
