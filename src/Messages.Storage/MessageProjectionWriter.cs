using Messages.Domain;
using Messages.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.EntityFrameworkCore;

namespace Messages.Storage;

/// <summary>
/// Атомарная запись всех MV одного события. Общий путь incremental-проекции и Rebuild.
/// </summary>
public sealed class MessageProjectionWriter
{
    private readonly ReadDbContext _db;
    private readonly IReadModelStore<IMessages, MessageReadModel> _messages;
    private readonly IQueryableReadRepository<IMessages, InboxRowReadModel> _inboxReader;
    private readonly IReadModelStore<IMessages, InboxRowReadModel> _inbox;
    private readonly IQueryableReadRepository<IMessages, LastReadReadModel> _cursorReader;
    private readonly IReadModelStore<IMessages, LastReadReadModel> _cursors;

    public MessageProjectionWriter(
        ReadDbContext db,
        IReadModelStore<IMessages, MessageReadModel> messages,
        IQueryableReadRepository<IMessages, InboxRowReadModel> inboxReader,
        IReadModelStore<IMessages, InboxRowReadModel> inbox,
        IQueryableReadRepository<IMessages, LastReadReadModel> cursorReader,
        IReadModelStore<IMessages, LastReadReadModel> cursors)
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
        foreach (var addressee in row.To.DistinctBy(item => (item.Product, item.Role)))
        {
            var id = DeterministicId.For("inbox", addressee.Product, addressee.Role, row.Id.ToString("N"));
            var existing = await _inboxReader.GetQueryable()
                .FirstOrDefaultAsync(item => item.Product == addressee.Product && item.Role == addressee.Role
                                             && item.MessageId == row.Id, cancellationToken)
                .ConfigureAwait(false)
                           ?? new InboxRowReadModel { Id = id, Role = addressee.Role, Product = addressee.Product };

            existing.Product = addressee.Product;
            existing.SourceProduct = row.Product;
            existing.Role = addressee.Role;
            existing.MessageId = row.Id;
            existing.From = row.Role;
            existing.Text = row.Text;
            existing.Timestamp = row.Timestamp;
            existing.Version = row.Version;
            await _inbox.UpsertAsync(existing, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ProjectReadReceiptsAsync(MessageReadModel row, CancellationToken cancellationToken)
    {
        foreach (var receipt in row.ReadReceipts)
        {
            var inboxRow = await _inboxReader.GetQueryable()
                .FirstOrDefaultAsync(item => item.Product == receipt.Product && item.Role == receipt.Role
                                             && item.MessageId == row.Id, cancellationToken)
                .ConfigureAwait(false);
            if (inboxRow is not null)
            {
                inboxRow.ReadAt = receipt.Moment;
                await _inbox.UpsertAsync(inboxRow, cancellationToken).ConfigureAwait(false);
            }

            var cursor = await _cursorReader.GetQueryable()
                .FirstOrDefaultAsync(item => item.Role == receipt.Role && item.Product == receipt.Product, cancellationToken)
                .ConfigureAwait(false)
                         ?? new LastReadReadModel
                         {
                             Id = DeterministicId.For("last_read", receipt.Product, receipt.Role),
                             Product = receipt.Product,
                             Role = receipt.Role
                         };
            if (cursor.LastReadAt is null || cursor.LastReadAt < receipt.Moment)
            {
                cursor.LastReadAt = receipt.Moment;
                await _cursors.UpsertAsync(cursor, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
