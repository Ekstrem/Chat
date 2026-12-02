using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Domain.Abstraction;

/// <summary>Адресаты сообщения как пары (product получателя, role).</summary>
public interface IAddressee : IValueObject
{
    IReadOnlyList<IAddresseeItem> Items { get; }
}
