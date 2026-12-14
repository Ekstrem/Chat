using System.Data;
using Board.Api.Storage;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Board.Api.Queries;

/// <summary>DTF query handler: читает исключительно опубликованную PostgreSQL MV.</summary>
public sealed class BoardReadService : IQueryHandler
{
    private static readonly HashSet<string> Statuses = new(StringComparer.Ordinal)
    {
        "Идея", "На проработке", "ToDo", "В работе", "В паузе", "На проверке", "Закрыта", "Отклонена"
    };
    private readonly BoardDbContext _db;
    private readonly BoardCursorCodec _cursor;
    private readonly BoardOptions _options;
    private readonly TimeProvider _clock;

    public BoardReadService(BoardDbContext db, BoardCursorCodec cursor,
        IOptions<BoardOptions> options, TimeProvider clock)
    {
        _db = db;
        _cursor = cursor;
        _options = options.Value;
        _clock = clock;
    }

    public async Task<BoardListDto> ListAsync(string product, string subject, string role,
        string? status, int limit, string? cursor, bool myActions, CancellationToken cancellationToken)
    {
        if (limit is < 1 or > 100) throw new ArgumentException("limit: допустимо 1..100");
        if (status is not null && !Statuses.Contains(status))
            throw new ArgumentException("Неподдерживаемый status");
        return await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
        await using var tx = await _db.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);
        var snapshot = await SnapshotAsync(product, cancellationToken);
        var filter = myActions ? "my-actions" : status ?? string.Empty;
        var query = _db.Cards.AsNoTracking().Where(row =>
            row.Product == product && row.Generation == snapshot.Generation);
        if (myActions) query = query.Where(row => row.NextRole == role);
        else if (status is not null) query = query.Where(row => row.Status == status);
        var total = await query.CountAsync(cancellationToken);
        if (!string.IsNullOrEmpty(cursor))
        {
            var decoded = _cursor.Decode(cursor);
            if (decoded.Generation != snapshot.Generation)
                throw new BoardCursorConflictException();
            if (decoded.Product != product || decoded.Subject != subject || decoded.Filter != filter)
                throw new ArgumentException("Cursor привязан к другому запросу");
            query = query.Where(row => string.Compare(row.CardId, decoded.CardId) > 0);
        }
        var page = await query.OrderBy(row => row.CardId).Take(limit + 1).ToListAsync(cancellationToken);
        var hasMore = page.Count > limit;
        if (hasMore) page.RemoveAt(limit);
        var next = hasMore ? _cursor.Encode(snapshot.Generation, product, subject, filter,
            page[^1].CardId) : null;
        await tx.CommitAsync(cancellationToken);
        return new BoardListDto(snapshot, page.Select(BoardCardDto.FromRow).ToArray(), total, next);
        });
    }

    public async Task<BoardItemDto?> CardAsync(string product, string cardId, CancellationToken cancellationToken)
    {
        return await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
        await using var tx = await _db.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);
        var snapshot = await SnapshotAsync(product, cancellationToken);
        var row = await _db.Cards.AsNoTracking().SingleOrDefaultAsync(card =>
            card.Product == product && card.Generation == snapshot.Generation && card.CardId == cardId,
            cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return row is null ? null : new BoardItemDto(snapshot, BoardCardDto.FromRow(row));
        });
    }

    private async Task<BoardSnapshotDto> SnapshotAsync(string product, CancellationToken cancellationToken)
    {
        var sync = await _db.Sync.AsNoTracking().SingleOrDefaultAsync(row => row.Product == product,
            cancellationToken);
        if (sync?.ActiveGeneration is not long active) throw new BoardNotBuiltException();
        var generation = await _db.Generations.AsNoTracking().SingleAsync(row =>
            row.Product == product && row.Generation == active, cancellationToken);
        var maxAge = TimeSpan.FromSeconds(Math.Max(1, _options.MaxAgeSeconds));
        var freshness = sync.LastAttemptResult == "ok"
                        && sync.LastSuccessfulCheckAt.HasValue
                        && _clock.GetUtcNow() - sync.LastSuccessfulCheckAt.Value <= maxAge
            ? "fresh"
            : "stale";
        return new BoardSnapshotDto(generation.Generation, generation.CommitSha,
            generation.RulesVersion, generation.PublishedAt, sync.LastCheckedAt, freshness);
    }
}
