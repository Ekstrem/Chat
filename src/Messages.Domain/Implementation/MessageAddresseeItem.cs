using Messages.Domain.Abstraction;

namespace Messages.Domain.Implementation;

/// <summary>Адресат (product получателя, @role или ALL).</summary>
internal sealed class MessageAddresseeItem : IAddresseeItem
{
    public string Product { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;

    private MessageAddresseeItem() { }

    public static IAddresseeItem CreateInstance(string product, string role)
        => new MessageAddresseeItem { Product = product, Role = role };
}
