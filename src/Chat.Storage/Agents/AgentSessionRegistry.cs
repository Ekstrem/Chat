using Chat.Agents.Domain.Abstraction;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Chat.Storage.Agents;

/// <summary>Строка занятой активной sessionId. Не MV: это command-side reservation.</summary>
public sealed class AgentSessionReservationRow
{
    public string Product { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public long RegisteredAt { get; set; }
}

/// <summary>Уникальность sessionId решается транзакцией БД, а не состоянием проекции.</summary>
public sealed class AgentSessionRegistry : IAgentSessionRegistry
{
    private readonly ReadDbContext _db;

    public AgentSessionRegistry(ReadDbContext db) => _db = db;

    public async Task<AgentSessionReservation> TryReserveAsync(
        string product, string role, string sessionId, CancellationToken cancellationToken)
    {
        var existing = await _db.AgentSessionReservations
            .SingleOrDefaultAsync(row => row.Product == product && row.Role == role, cancellationToken);
        var previous = existing?.SessionId;
        try
        {
            if (existing is null)
            {
                _db.AgentSessionReservations.Add(new AgentSessionReservationRow
                {
                    Product = product, Role = role, SessionId = sessionId, RegisteredAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                });
            }
            else if (existing.SessionId != sessionId)
            {
                existing.SessionId = sessionId;
                existing.RegisteredAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
            else
            {
                return new AgentSessionReservation(true, previous);
            }
            await _db.SaveChangesAsync(cancellationToken);
            return new AgentSessionReservation(true, previous);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error))
        {
            _db.ChangeTracker.Clear();
            return new AgentSessionReservation(false, previous);
        }
    }

    public async Task RollbackAsync(
        string product, string role, string sessionId, string? previousSessionId, CancellationToken cancellationToken)
    {
        var row = await _db.AgentSessionReservations
            .SingleOrDefaultAsync(item => item.Product == product && item.Role == role, cancellationToken);
        if (row is null || row.SessionId != sessionId) return;
        if (previousSessionId is null)
        {
            _db.AgentSessionReservations.Remove(row);
        }
        else
        {
            row.SessionId = previousSessionId;
        }
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task ReleaseAsync(string product, string role, CancellationToken cancellationToken)
    {
        var row = await _db.AgentSessionReservations
            .SingleOrDefaultAsync(item => item.Product == product && item.Role == role, cancellationToken);
        if (row is null) return;
        _db.AgentSessionReservations.Remove(row);
        await _db.SaveChangesAsync(cancellationToken);
    }

    private static bool IsUniqueViolation(DbUpdateException error)
        => error.InnerException is PostgresException { SqlState: "23505" };
}
