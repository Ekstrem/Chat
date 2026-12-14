using Messages.Domain;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.InternalContracts;

/// <summary>Полная проекция Message.</summary>
public sealed class MessageReadModel : IReadModel<IMessages>
{
    public Guid Id { get; set; }
    public string Product { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public long Timestamp { get; set; }
    public List<AddresseeView> To { get; set; } = new();
    public string Text { get; set; } = string.Empty;
    public List<Guid> Attachments { get; set; } = new();
    public Guid? ReplyTo { get; set; }
    public Dictionary<string, string> ExtendedFields { get; set; } = new();
    public List<ReadReceiptView> ReadReceipts { get; set; } = new();
    public long Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

/// <summary>Адресат проекции: product получателя и роль.</summary>
public sealed class AddresseeView
{
    public string Product { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
}

/// <summary>Отметка о прочтении в проекции сообщения.</summary>
public sealed class ReadReceiptView
{
    public string Product { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public long Moment { get; set; }
}
