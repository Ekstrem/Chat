using Chat.Domain;
using Chat.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.EntityFrameworkCore;

namespace Chat.Storage;

/// <summary>
/// Атомарная запись всех MV одного события. Общий путь incremental-проекции и Rebuild.
/// </summary>
public sealed class MessageProjectionWriter
{
    private readonly ReadDbContext _db;
    private readonly IReadModelStore<IChat, MessageReadModel> _messages;
    private readonly IReadRepository<IChat, InboxRowReadModel> _inboxReader;
    private readonly IReadModelStore<IChat, InboxRowReadModel> _inbox;
    private readonly IQueryableReadRepository<IChat, LastReadReadModel> _cursorReader;
    private readonly IReadModelStore<IChat, LastReadReadModel> _cursors;

    public MessageProjectionWriter(
        ReadDbContext db,
        IReadModelStore<IChat, MessageReadModel> messages,
        IReadRepository<IChat, InboxRowReadModel> inboxReader,
        IReadModelStore<IChat, InboxRowReadModel> inbox,
        IQueryableReadRepository<IChat, LastReadReadModel> cursorReader,
        IReadModelStore<IChat, LastReadReadModel> cursors)
    {
        _db = db;
        _messages = messages;
        _inboxReader = inboxReader;
        _inbox = inbox;
        _cursorReader = cursorReader;
        _cursors = cursors;
    }

    public async Task UpsertAsync(
        MessageReadModel row,
        string commandName,
        CancellationToken cancellationToken)
    {
        if (!_db.Database.IsRelational())
        {
            await WriteAllAsync(row, commandName, cancellationToken).ConfigureAwait(false);
            return;
        }

        // EnableRetryOnFailure требует выполнять ручную транзакцию внутри execution strategy.
        // Все операции идемпотентны, поэтому повтор всей атомарной пачки безопасен.
        await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await WriteAllAsync(row, commandName, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    private async Task WriteAllAsync(
        MessageReadModel row,
        string commandName,
        CancellationToken cancellationToken)
    {
        await _messages.UpsertAsync(row, cancellationToken).ConfigureAwait(false);

        if (string.Equals(commandName, "SendMessage", StringComparison.Ordinal))
        {
            await ProjectInboxAsync(row, cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(commandName, "ReadMessage", StringComparison.Ordinal))
        {
            await ProjectReadReceiptsAsync(row, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ProjectInboxAsync(MessageReadModel row, CancellationToken cancellationToken)
    {
        foreach (var addressee in row.To.Distinct(StringComparer.Ordinal))
        {
            var id = DeterministicId.For("inbox", addressee, row.Id.ToString("N"));
            var existing = await _inboxReader.GetByIdAsync(id, cancellationToken).ConfigureAwait(false)
                           ?? new InboxRowReadModel { Id = id, Role = addressee };

            existing.Product = row.Product;
            existing.MessageId = row.Id;
            existing.From = row.Role;
            existing.Text = row.Text;
            existing.Timestamp = row.Timestamp;
            await _inbox.UpsertAsync(existing, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ProjectReadReceiptsAsync(MessageReadModel row, CancellationToken cancellationToken)
    {
        foreach (var receipt in row.ReadReceipts)
        {
            var inboxId = DeterministicId.For("inbox", receipt.Addressee, row.Id.ToString("N"));
            var inboxRow = await _inboxReader.GetByIdAsync(inboxId, cancellationToken).ConfigureAwait(false);
            if (inboxRow is not null)
            {
                inboxRow.ReadAt = receipt.Moment;
                await _inbox.UpsertAsync(inboxRow, cancellationToken).ConfigureAwait(false);
            }

            var cursor = await _cursorReader.GetQueryable()
                .FirstOrDefaultAsync(item => item.Role == receipt.Addressee && item.Product == row.Product, cancellationToken)
                .ConfigureAwait(false)
                         ?? new LastReadReadModel
                         {
                             Id = DeterministicId.For("last_read", row.Product, receipt.Addressee),
                             Product = row.Product,
                             Role = receipt.Addressee
                         };
            if (cursor.LastReadAt is null || cursor.LastReadAt < receipt.Moment)
            {
                cursor.LastReadAt = receipt.Moment;
                await _cursors.UpsertAsync(cursor, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
