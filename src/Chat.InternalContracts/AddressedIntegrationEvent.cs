namespace Chat.InternalContracts;

/// <summary>Published Language chat.message-addressed.v1; без текста и внутренних VO.</summary>
public sealed class AddressedIntegrationEvent
{
    public const string Type = "chat.message-addressed.v1";

    public Guid EventId { get; set; }
    public string EventType { get; set; } = Type;
    public long OccurredAt { get; set; }
    public long Version { get; set; }
    public string Product { get; set; } = string.Empty;
    public Guid MessageId { get; set; }
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
    public Guid? CorrelationId { get; set; }

    /// <summary>Для chat.agent-registered/deregistered: роль агента.</summary>
    public string? Role { get; set; }

    /// <summary>Для chat.agent-registered: активная сессия.</summary>
    public string? SessionId { get; set; }

    /// <summary>Для chat.agent-registered: метка регистрации, Unix ms.</summary>
    public long? RegisteredAt { get; set; }
}
