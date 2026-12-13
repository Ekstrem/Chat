using Messages.Domain.Abstraction;

namespace Messages.Domain.Implementation;

/// <summary>Отметка о прочтении адресатом (product, role).</summary>
internal sealed class MessageReadReceipt : IReadReceipt
{
    public string Product { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;
    public long Moment { get; init; }

    /// <summary>Legacy Event Store JSON: прежнее поле addressee.</summary>
    public string Addressee { get; init; } = string.Empty;

    private MessageReadReceipt() { }

    public static IReadReceipt CreateInstance(string product, string role, long moment)
        => new MessageReadReceipt { Product = product, Role = role, Moment = moment };

    public static (string Product, string Role) Identity(IReadReceipt receipt, string fallbackProduct)
    {
        if (receipt is MessageReadReceipt legacy && string.IsNullOrWhiteSpace(legacy.Product) &&
            !string.IsNullOrWhiteSpace(legacy.Addressee))
        {
            return (fallbackProduct, legacy.Addressee);
        }
        return (receipt.Product, receipt.Role);
    }
}
