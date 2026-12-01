using Chat.Domain;
using Chat.Domain.Abstraction;
using Chat.Domain.Implementation;
using Chat.InternalContracts;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Chat.Storage;

/// <summary>
/// Проектор одного сохранённого события для Rebuild-сервиса (QG-307).
/// Применяет <see cref="DomainEventEntry"/> к Read Store — те же MV,
/// что строит <see cref="MessageEventHandler"/> инкрементально.
/// </summary>
public sealed class MessageEventProjector : IEventProjector
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IValueObjectSerializer _serializer;

    public MessageEventProjector(IServiceScopeFactory scopeFactory, IValueObjectSerializer serializer)
    {
        _scopeFactory = scopeFactory;
        _serializer = serializer;
    }

    public async Task ProjectAsync(DomainEventEntry entry, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var provider = scope.ServiceProvider;
        var messageStore = provider.GetRequiredService<IReadModelStore<IChat, MessageReadModel>>();
        var messageReader = provider.GetRequiredService<IReadRepository<IChat, MessageReadModel>>();
        var readDb = provider.GetRequiredService<ReadDbContext>();

        var existing = await messageReader.GetByIdAsync(entry.Id, cancellationToken).ConfigureAwait(false);
        if (existing is not null && existing.Version >= entry.Version)
        {
            return;
        }

        var vos = _serializer.Deserialize(entry.ChangedValueObjectsJson);
        var row = BuildMessage(entry, vos, existing);
        await messageStore.UpsertAsync(row, cancellationToken).ConfigureAwait(false);

        if (string.Equals(entry.CommandName, "SendMessage", StringComparison.Ordinal))
        {
            await ProjectInboxAsync(readDb, row, cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(entry.CommandName, "ReadMessage", StringComparison.Ordinal))
        {
            await ProjectReadReceiptAsync(readDb, row, cancellationToken).ConfigureAwait(false);
        }
    }

    private static MessageReadModel BuildMessage(
        DomainEventEntry entry,
        System.Collections.Generic.IReadOnlyDictionary<string, DigiTFactory.Libraries.SeedWorks.TacticalPatterns.IValueObject> vos,
        MessageReadModel? existing)
    {
        vos.TryGetValue("Root", out var rootValue);
        var root = rootValue as IMessageRoot;
        vos.TryGetValue("Text", out var textValue);
        var text = textValue as IMessageText;
        vos.TryGetValue("To", out var toValue);
        var addressee = toValue as IAddressee;
        vos.TryGetValue("Attachments", out var attValue);
        var attachments = attValue as IAttachmentList;
        vos.TryGetValue("ExtendedFields", out var extValue);
        var extended = extValue as IExtendedFields;
        vos.TryGetValue("ReadReceipts", out var recValue);
        var receipts = (recValue as IReadReceipts)?.Items;
        vos.TryGetValue("Reply", out var replyValue);
        var reply = replyValue as Chat.Domain.Implementation.MessageReply;

        var now = DateTimeOffset.UtcNow.ToString("o");

        return new MessageReadModel
        {
            Id = entry.Id,
            Product = root?.Product ?? existing?.Product ?? string.Empty,
            Role = root?.Role ?? existing?.Role ?? string.Empty,
            Timestamp = root?.Timestamp ?? existing?.Timestamp ?? entry.Version,
            To = addressee?.To.ToList() ?? existing?.To ?? new List<string>(),
            Text = text?.Value ?? existing?.Text ?? string.Empty,
            Attachments = attachments?.Items.ToList() ?? existing?.Attachments ?? new List<Guid>(),
            ReplyTo = reply?.To ?? existing?.ReplyTo,
            ExtendedFields = extended is null
                ? existing?.ExtendedFields ?? new Dictionary<string, string>()
                : new Dictionary<string, string>(extended.Items),
            ReadReceipts = receipts is null
                ? existing?.ReadReceipts ?? new List<ReadReceiptView>()
                : receipts.Select(r => new ReadReceiptView { Addressee = r.Addressee, Moment = r.Moment }).ToList(),
            Version = entry.Version,
            CreatedAt = existing?.CreatedAt ?? now,
            UpdatedAt = now
        };
    }

    private static async Task ProjectInboxAsync(
        ReadDbContext readDb, MessageReadModel row, CancellationToken cancellationToken)
    {
        foreach (var addressee in row.To)
        {
            var id = DeterministicId.For("inbox", addressee, row.Id.ToString("N"));
            var existing = await readDb.Inbox
                .FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
                .ConfigureAwait(false);

            if (existing is null)
            {
                readDb.Inbox.Add(new InboxRowReadModel
                {
                    Id = id,
                    Role = addressee,
                    Product = row.Product,
                    MessageId = row.Id,
                    From = row.Role,
                    Text = row.Text,
                    Timestamp = row.Timestamp,
                    ReadAt = null
                });
            }
            else
            {
                existing.Product = row.Product;
                existing.From = row.Role;
                existing.Text = row.Text;
                existing.Timestamp = row.Timestamp;
            }
        }

        await readDb.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ProjectReadReceiptAsync(
        ReadDbContext readDb, MessageReadModel row, CancellationToken cancellationToken)
    {
        foreach (var receipt in row.ReadReceipts)
        {
            var id = DeterministicId.For("inbox", receipt.Addressee, row.Id.ToString("N"));
            var inboxRow = await readDb.Inbox
                .FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
                .ConfigureAwait(false);
            if (inboxRow is not null) inboxRow.ReadAt = receipt.Moment;

            var cursorId = DeterministicId.For("last_read", receipt.Addressee);
            var cursor = await readDb.LastRead
                .FirstOrDefaultAsync(item => item.Id == cursorId, cancellationToken)
                .ConfigureAwait(false);
            if (cursor is null)
            {
                readDb.LastRead.Add(new LastReadReadModel
                {
                    Id = cursorId, Role = receipt.Addressee, LastReadAt = receipt.Moment
                });
            }
            else if (cursor.LastReadAt is null || cursor.LastReadAt < receipt.Moment)
            {
                cursor.LastReadAt = receipt.Moment;
            }
        }

        await readDb.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}