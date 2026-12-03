using Chat.InternalContracts;

namespace Chat.Storage;

/// <summary>Durable integration log: стабильный eventId + монотонный sequence + JSON payload.</summary>
public sealed class IntegrationEventEntry
{
    public Guid Id { get; set; }
    public long Sequence { get; set; }
    public AddressedIntegrationEvent Payload { get; set; } = new();
}
