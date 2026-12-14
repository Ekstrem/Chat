using Messages.Domain;
using Messages.Domain.Abstraction;
using Messages.Domain.Implementation;
using Messages.InternalContracts;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.CommandRepository.Postgres.Repositories;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.Extensions.DependencyInjection;

namespace Messages.Storage;

/// <summary>Проектор сохранённого события для библиотечного Rebuild (QG-307).</summary>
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
        var messageReader = provider.GetRequiredService<IReadRepository<IMessages, MessageReadModel>>();
        var writer = provider.GetRequiredService<MessageProjectionWriter>();

        var existing = await messageReader.GetByIdAsync(entry.Id, cancellationToken).ConfigureAwait(false);
        if (existing is not null && existing.Version >= entry.Version)
        {
            return;
        }

        var vos = _serializer.Deserialize(entry.ChangedValueObjectsJson);
        var row = BuildMessage(entry, vos, existing);
        await writer.UpsertAsync(row, entry.CommandName, cancellationToken).ConfigureAwait(false);
    }

    private static MessageReadModel BuildMessage(
        DomainEventEntry entry,
        IReadOnlyDictionary<string, IValueObject> vos,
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
        var reply = replyValue as MessageReply;
        var now = DateTimeOffset.UtcNow.ToString("o");
        var product = root?.Product ?? existing?.Product ?? string.Empty;
        var targets = addressee is null ? null : MessageAddressee.Materialize(addressee, product);

        return new MessageReadModel
        {
            Id = entry.Id,
            Product = product,
            Role = root?.Role ?? existing?.Role ?? string.Empty,
            Timestamp = root?.Timestamp ?? existing?.Timestamp ?? entry.Version,
            To = targets?.Select(item => new AddresseeView { Product = item.Product, Role = item.Role }).ToList()
                 ?? existing?.To ?? new List<AddresseeView>(),
            Text = text?.Value ?? existing?.Text ?? string.Empty,
            Attachments = attachments?.Items.ToList() ?? existing?.Attachments ?? new List<Guid>(),
            ReplyTo = reply?.To ?? existing?.ReplyTo,
            ExtendedFields = extended is null
                ? existing?.ExtendedFields ?? new Dictionary<string, string>()
                : new Dictionary<string, string>(extended.Items),
            ReadReceipts = receipts is null
                ? existing?.ReadReceipts ?? new List<ReadReceiptView>()
                : receipts.Select(receipt =>
                {
                    var identity = MessageReadReceipt.Identity(receipt, product);
                    return new ReadReceiptView
                    {
                        Product = identity.Product,
                        Role = identity.Role,
                        Moment = receipt.Moment
                    };
                }).ToList(),
            Version = entry.Version,
            CreatedAt = existing?.CreatedAt ?? now,
            UpdatedAt = now
        };
    }
}
