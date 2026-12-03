namespace Chat.InternalContracts.Views;

/// <summary>Элемент inbox: только адресованное роли и новее её курсора.</summary>
public sealed class InboxItemView
{
    public Guid MessageId { get; set; }
    public string Product { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public long Timestamp { get; set; }
    public string Text { get; set; } = string.Empty;
}

/// <summary>Ответ <c>Messages.ReadInbox</c> (MCP <c>read_inbox</c>).</summary>
public sealed class InboxView
{
    public string Role { get; set; } = string.Empty;

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Product { get; set; }

    public long? Since { get; set; }

    /// <summary>Версия (timestamp), до которой inbox прочитан. Курсор для следующего вызова.</summary>
    public long ReadUpTo { get; set; }

    /// <summary>MAX(version) проекции адресата до применения курсора роли.</summary>
    public long StoreVersion { get; set; }

    public List<InboxItemView> Messages { get; set; } = new();
}

/// <summary>Элемент сводки «что нового».</summary>
public sealed class SummaryItemView
{
    public Guid MessageId { get; set; }
    public string Product { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public List<AddresseeView> To { get; set; } = new();
    public long Timestamp { get; set; }
    public string Text { get; set; } = string.Empty;
}

/// <summary>Ответ <c>Messages.Recent</c>.</summary>
public sealed class SummaryView
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Product { get; set; }

    public long Since { get; set; }
    public List<SummaryItemView> Messages { get; set; } = new();
}

/// <summary>Полная проекция сообщения для поиска.</summary>
public sealed class MessageView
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
    public List<ReadReceiptItemView> ReadReceipts { get; set; } = new();
}

public sealed class ReadReceiptItemView
{
    public string Product { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public long Moment { get; set; }
}