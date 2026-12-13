using Messages.Domain.Abstraction;

namespace Messages.Domain.Implementation;

/// <summary>Набор отметок о прочтении (0..n).</summary>
internal sealed class MessageReceipts : IReadReceipts
{
    private MessageReceipts() { }

    public MessageReceipts(IReadOnlyList<IReadReceipt> items) => Items = items;

    public IReadOnlyList<IReadReceipt> Items { get; init; } = Array.Empty<IReadReceipt>();
}
