using Agents.InternalContracts;
using Microsoft.EntityFrameworkCore;

namespace Agents.Storage;

/// <summary>Идемпотентная запись и replay registry-событий BC-Agents.</summary>
public sealed class RegistryEventLog
{
    private readonly AgentsDbContext _db;
    private readonly RegistryEventHub _hub;

    public RegistryEventLog(AgentsDbContext db, RegistryEventHub hub)
    {
        _db = db;
        _hub = hub;
    }

    public async Task AppendAsync(AgentRegistryEvent payload, CancellationToken cancellationToken)
    {
        if (await _db.RegistryEvents.AsNoTracking().AnyAsync(entry => entry.Id == payload.EventId, cancellationToken)
                .ConfigureAwait(false))
        {
            return;
        }

        var added = new RegistryEventEntry { Id = payload.EventId, Payload = payload };
        _db.RegistryEvents.Add(added);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        _hub.Publish(added);
    }

    public async Task<string?> FindProductByRoleAsync(string role, CancellationToken cancellationToken)
    {
        return await _db.RegistryEvents.AsNoTracking()
            .Where(entry => entry.Payload.EventType == AgentRegistryEvent.RegisteredType
                            && entry.Payload.Role == role)
            .OrderByDescending(entry => entry.Sequence)
            .Select(entry => entry.Payload.Product)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RegistryEventEntry>> ReplayAfterAsync(        string? lastEventId, string product, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(lastEventId)) return Array.Empty<RegistryEventEntry>();
        if (!Guid.TryParse(lastEventId, out var id)) throw new UnknownRegistryCursorException(lastEventId);
        var cursor = await _db.RegistryEvents.AsNoTracking()
            .SingleOrDefaultAsync(entry => entry.Id == id, cancellationToken).ConfigureAwait(false);
        if (cursor is null) throw new UnknownRegistryCursorException(lastEventId);
        var rows = await _db.RegistryEvents.AsNoTracking()
            .Where(entry => entry.Sequence > cursor.Sequence)
            .OrderBy(entry => entry.Sequence)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Where(entry => entry.Payload.Product == product).ToList();
    }
}
