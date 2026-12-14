using System.Text.Json;
using Chat.Domain;
using DigiTFactory.Libraries.CommandRepository.Postgres;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using Chat.InternalContracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Chat.Storage;

/// <summary>Durable integration log с идемпотентной записью и восстановлением из Event Store.</summary>
public sealed class IntegrationEventLog
{
    private readonly ReadDbContext _readStore;
    private readonly EventStoreDbContext _eventStore;
    private readonly IValueObjectSerializer _serializer;
    private readonly IntegrationEventHub _hub;
    private readonly ILogger<IntegrationEventLog> _logger;

    public IntegrationEventLog(
        ReadDbContext readStore,
        EventStoreDbContext eventStore,
        IValueObjectSerializer serializer,
        IntegrationEventHub hub,
        ILogger<IntegrationEventLog> logger)
    {
        _readStore = readStore;
        _eventStore = eventStore;
        _serializer = serializer;
        _hub = hub;
        _logger = logger;
    }

    public async Task AppendDomainEventAsync(IDomainEvent<IChat> domainEvent, CancellationToken cancellationToken)
    {
        var events = AddressedIntegrationEventFactory.FromDomain(domainEvent);
        await AppendAsync(events, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>ADR-005: реестр агентов обновляется через тот же durable log/SSE.</summary>
    public async Task AppendAgentEventAsync(IDomainEvent<Chat.Agents.Domain.IAgents> domainEvent, CancellationToken cancellationToken)
    {
        var events = Agents.AgentIntegrationEventFactory.FromDomain(domainEvent);
        if (events.Count == 0
            && string.Equals(domainEvent.Command.CommandName, "DeregisterSession", StringComparison.Ordinal))
        {
            var role = domainEvent.Command.SubjectName;
            var product = await _readStore.IntegrationEvents.AsNoTracking()
                .Where(entry => entry.Payload.EventType == Agents.AgentIntegrationEventFactory.RegisteredType
                                && entry.Payload.Role == role)
                .OrderByDescending(entry => entry.Sequence)
                .Select(entry => entry.Payload.Product)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(product))
            {
                events = Agents.AgentIntegrationEventFactory.FromDeregister(domainEvent, product);
            }
        }
        await AppendAsync(events, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Восстановить отсутствующие integration events после crash между commit и log.</summary>
    public async Task SynchronizeFromEventStoreAsync(CancellationToken cancellationToken)
    {
        var entries = await _eventStore.Set<DomainEventEntry>()
            .AsNoTracking()
            .Where(entry => entry.CommandName == "SendMessage")
            .OrderBy(entry => entry.Version)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var entry in entries)
        {
            // Legacy-событие с несовместимым payload не должно убивать весь синк и SSE-поток.
            try
            {
                var events = AddressedIntegrationEventFactory.FromEntry(entry, _serializer);
                await AppendAsync(events, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException)
            {
                _logger.LogWarning(
                    exception,
                    "Integration log: пропущено несовместимое событие {EventId} ({CommandName}) из Event Store.",
                    entry.Id,
                    entry.CommandName);
            }
        }
    }

    public async Task<IReadOnlyList<IntegrationEventEntry>> ReplayAfterAsync(
        string? lastEventId,
        string product,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(lastEventId)) return Array.Empty<IntegrationEventEntry>();
        if (!Guid.TryParse(lastEventId, out var id)) throw new UnknownIntegrationCursorException(lastEventId);
        var cursor = await _readStore.IntegrationEvents.AsNoTracking()
            .SingleOrDefaultAsync(entry => entry.Id == id, cancellationToken).ConfigureAwait(false);
        if (cursor is null) throw new UnknownIntegrationCursorException(lastEventId);
        var rows = await _readStore.IntegrationEvents.AsNoTracking()
            .Where(entry => entry.Sequence > cursor.Sequence)
            .OrderBy(entry => entry.Sequence)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Where(entry => entry.Payload.Product == product).ToList();
    }

    private async Task AppendAsync(
        IReadOnlyList<AddressedIntegrationEvent> events,
        CancellationToken cancellationToken)
    {
        if (events.Count == 0) return;
        var ids = events.Select(item => item.EventId).ToArray();
        var existing = await _readStore.IntegrationEvents
            .Where(entry => ids.Contains(entry.Id))
            .Select(entry => entry.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var known = existing.ToHashSet();
        var added = events.Where(item => !known.Contains(item.EventId))
            .Select(item => new IntegrationEventEntry { Id = item.EventId, Payload = item })
            .ToList();
        if (added.Count == 0) return;
        await _readStore.IntegrationEvents.AddRangeAsync(added, cancellationToken).ConfigureAwait(false);
        await _readStore.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var entry in added) _hub.Publish(entry);
    }
}
