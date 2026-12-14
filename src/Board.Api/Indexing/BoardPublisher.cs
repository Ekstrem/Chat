using System.Data;
using System.Security.Cryptography;
using System.Text;
using Board.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Board.Api.Indexing;

/// <summary>Публикует только полный валидный снимок; read-only git, транзакция в собственной БД.</summary>
public sealed class BoardPublisher
{
    private readonly BoardDbContext _db;
    private readonly IGitSnapshotReader _git;
    private readonly BoardCardParser _parser;
    private readonly BoardOptions _options;
    private readonly TimeProvider _clock;
    private readonly BoardVerdictVerifier _verifier;

    public BoardPublisher(BoardDbContext db, IGitSnapshotReader git, BoardCardParser parser,
        IOptions<BoardOptions> options, TimeProvider clock, BoardVerdictVerifier verifier)
    {
        _db = db;
        _git = git;
        _parser = parser;
        _options = options.Value;
        _clock = clock;
        _verifier = verifier;
    }

    public async Task PublishAsync(string product, CancellationToken cancellationToken)
    {
        if (!_options.Projects.TryGetValue(product, out var project))
            throw new ArgumentException("Продукт отсутствует в доверенной конфигурации", nameof(product));
        long? observedGeneration = null;
        string? rulesVersion = null;
        try
        {
            if (project.RulesEpoch <= 0)
                throw new InvalidOperationException("Board:Projects:RulesEpoch должен быть положительным");
            // Снимок указателя ДО длительного чтения git: старый цикл не подменит новый.
            observedGeneration = await _db.Sync.AsNoTracking()
                .Where(row => row.Product == product)
                .Select(row => row.ActiveGeneration)
                .SingleOrDefaultAsync(cancellationToken);
            var paths = project.CardPaths;
            if (paths.Count != paths.Distinct(StringComparer.Ordinal).Count())
                throw new InvalidOperationException("Дубли путей в манифесте");
            foreach (var path in paths) GitSnapshotReader.ValidatePath(path);
            rulesVersion = BoardRulesVersion.Compute(_options, project);
            var sha = await _git.ReadHeadAsync(project.RepositoryPath, project.Branch, cancellationToken);
            var cards = new List<BoardSourceCard>();
            foreach (var path in paths)
            {
                var text = await _git.ReadCardTextAsync(project.RepositoryPath, sha, path, cancellationToken);
                // Card policy is selected by the parsed exact ID, never by untrusted path alone.
                var parsed = _parser.Parse(path, text, project.CoordinatorRole,
                    project.KnownRoles, project.ReviewerRoles,
                    product == "Chat" && (Path.GetFileName(path) == "DO-164.md"
                        || Path.GetFileName(path).StartsWith("DO-164-", StringComparison.Ordinal))
                        ? project.VerdictVerification?.Cards.GetValueOrDefault("DO-164") : null);
                if (parsed.VerdictLink is null && parsed.SubmissionSha is { } pendingSha
                    && !await _git.CommitExistsAsync(project.RepositoryPath, pendingSha, cancellationToken))
                    parsed = parsed with { NextAction = null, NextRole = null,
                        Diagnostic = "Сдача не существует как git commit в доверенном репозитории." };
                if (parsed.VerdictLink is { } link)
                {
                    var exists = await _git.CommitExistsAsync(project.RepositoryPath, link.SubmissionSha, cancellationToken);
                    bool? matched = exists && project.VerdictVerification is not null
                        ? await _verifier.VerifyAsync(product, parsed.CardId, link, project.VerdictVerification, cancellationToken)
                        : null;
                    parsed = matched == true
                        ? parsed with { NextAction = link.Verdict == "принято" ? "Закрыть" : "Доработать",
                            NextRole = link.ExecutorRole, Diagnostic = null }
                        : parsed with { NextAction = null, NextRole = null,
                            Diagnostic = exists ? "Вердикт не подтверждён сервисом сообщений." : "Сдача не существует как git commit в доверенном репозитории." };
                }
                cards.Add(parsed);
            }
            if (cards.Select(card => card.CardId).Distinct(StringComparer.Ordinal).Count() != cards.Count)
                throw new InvalidOperationException("Дубли cardId в манифесте");

            await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
            await using var transaction = await _db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted, cancellationToken);
            await LockProjectAsync(product, cancellationToken);
            var now = _clock.GetUtcNow();
            var sync = await EnsureSyncAsync(product, cancellationToken);
            var active = sync.ActiveGeneration is long id
                ? await _db.Generations.AsNoTracking().SingleAsync(row =>
                    row.Product == product && row.Generation == id, cancellationToken)
                : null;
            // Epoch — fence для нового цикла старого процесса после rolling-конфигурации.
            if (sync.MaxPublishedEpoch is long published && project.RulesEpoch < published)
            {
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            if (sync.MaxPublishedEpoch == project.RulesEpoch && active?.RulesVersion != rulesVersion)
                throw new BoardRulesConflictException(product);
            // Успех другого индексатора после начала этой сборки выигрывает без stale.
            if (sync.ActiveGeneration != observedGeneration)
            {
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            // Под блокировкой проекта отбрасываем смену HEAD.
            var latestHead = await _git.ReadHeadAsync(project.RepositoryPath, project.Branch, cancellationToken);
            if (!string.Equals(sha, latestHead, StringComparison.Ordinal))
                throw new InvalidOperationException("HEAD изменился до публикации; будет повторная сборка");
            if (sync.MaxPublishedEpoch == project.RulesEpoch
                && active?.CommitSha == sha && active.RulesVersion == rulesVersion
                && await SameCardsAsync(product, active.Generation, cards, cancellationToken))
            {
                sync.LastCheckedAt = now;
                sync.LastSuccessfulCheckAt = now;
                sync.LastAttemptResult = "ok";
                await _db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            var generation = (sync.ActiveGeneration ?? 0) + 1;
            _db.Generations.Add(new BoardGeneration
            {
                Product = product, Generation = generation, CommitSha = sha,
                RulesVersion = rulesVersion, RulesEpoch = project.RulesEpoch, PublishedAt = now
            });
            _db.Cards.AddRange(cards.Select(card => new BoardCard
            {
                Product = product,
                Generation = generation,
                CardId = card.CardId,
                Title = card.Title,
                Status = card.Status,
                SourcePath = card.SourcePath,
                NextAction = card.NextAction,
                NextRole = card.NextRole,
                BlockReason = card.BlockReason,
                UnblockCondition = card.UnblockCondition,
                Diagnostic = card.Diagnostic
            }));
            await _db.SaveChangesAsync(cancellationToken);
            sync.ActiveGeneration = generation;
            sync.MaxPublishedEpoch = project.RulesEpoch;
            sync.LastCheckedAt = now;
            sync.LastSuccessfulCheckAt = now;
            sync.LastAttemptResult = "ok";
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            });
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            _db.ChangeTracker.Clear();
            await MarkFailureAsync(product, project.RulesEpoch, rulesVersion,
                observedGeneration, cancellationToken);
            throw;
        }
    }

    private async Task<bool> SameCardsAsync(string product, long generation,
        List<BoardSourceCard> cards, CancellationToken cancellationToken)
    {
        var previous = await _db.Cards.AsNoTracking()
            .Where(row => row.Product == product && row.Generation == generation)
            .OrderBy(row => row.CardId).ToListAsync(cancellationToken);
        var current = cards.OrderBy(card => card.CardId, StringComparer.Ordinal).ToList();
        return previous.Count == current.Count && previous.Zip(current).All(pair =>
            pair.First.CardId == pair.Second.CardId && pair.First.Title == pair.Second.Title
            && pair.First.Status == pair.Second.Status && pair.First.SourcePath == pair.Second.SourcePath
            && pair.First.NextAction == pair.Second.NextAction && pair.First.NextRole == pair.Second.NextRole
            && pair.First.BlockReason == pair.Second.BlockReason
            && pair.First.UnblockCondition == pair.Second.UnblockCondition
            && pair.First.Diagnostic == pair.Second.Diagnostic);
    }

    private async Task MarkFailureAsync(string product, long rulesEpoch, string? rulesVersion,
        long? observedGeneration, CancellationToken cancellationToken)
    {
        await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted, cancellationToken);
            await LockProjectAsync(product, cancellationToken);
            var sync = await EnsureSyncAsync(product, cancellationToken);
            if (sync.ActiveGeneration != observedGeneration
                || sync.MaxPublishedEpoch is long published && rulesEpoch < published)
            {
                await transaction.CommitAsync(cancellationToken);
                return;
            }
            if (sync.MaxPublishedEpoch == rulesEpoch)
            {
                var active = await _db.Generations.AsNoTracking().SingleAsync(row =>
                    row.Product == product && row.Generation == sync.ActiveGeneration,
                    cancellationToken);
                if (rulesVersion is null || active.RulesVersion != rulesVersion)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return;
                }
            }
            sync.LastCheckedAt = _clock.GetUtcNow();
            sync.LastAttemptResult = "error";
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
    }

    private async Task<BoardSync> EnsureSyncAsync(string product, CancellationToken cancellationToken)
    {
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO board.board_sync (\"Product\", \"LastAttemptResult\") VALUES ({product}, {"unbuilt"}) ON CONFLICT (\"Product\") DO NOTHING",
            cancellationToken);
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM board.board_sync WHERE \"Product\" = {product} FOR UPDATE", cancellationToken);
        return await _db.Sync.SingleAsync(row => row.Product == product, cancellationToken);
    }

    private Task LockProjectAsync(string product, CancellationToken cancellationToken)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes("board:" + product));
        var key = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(digest);
        return _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({key})", cancellationToken);
    }
}
