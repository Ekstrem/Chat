using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.Domain.Abstraction;

/// <summary>Отметка о прочтении адресатом (product, role).</summary>
public interface IReadReceipt : IValueObject
{
    string Product { get; }
    string Role { get; }
    long Moment { get; }
}
