using Messages.Domain;
using Messages.Domain.Abstraction;
using Messages.Domain.Implementation;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.SeedWorks.Serialization;

namespace Messages.Storage;

/// <summary>
/// Восстановление состояния агрегата Message из журнала доменных событий.
/// Каждое событие несёт изменённые Value Object-ы; состояние складывается по версиям.
/// Сериализация — через библиотечный <see cref="IValueObjectSerializer"/> (JsonEnvelope).
/// </summary>
public static class MessageEventSerializer
{
    /// <summary>Восстановить анемичную модель по упорядоченным по версии событиям агрегата.</summary>
    public static IMessagesAnemicModel Rehydrate(
        IReadOnlyList<DomainEventEntry> events,
        IValueObjectSerializer serializer)
    {
        if (events.Count == 0)
        {
            throw new ArgumentException("Для восстановления состояния нужен хотя бы один event.", nameof(events));
        }

        var product = string.Empty;
        var role = string.Empty;
        var timestamp = 0L;
        var text = string.Empty;
        var addressee = MessageAddressee.Empty();
        var attachments = new List<Guid>();
        Guid? replyTo = null;
        var extendedFields = new Dictionary<string, string>();
        var receipts = new List<IReadReceipt>();

        foreach (var entry in events.OrderBy(item => item.Version))
        {
            var changed = string.IsNullOrWhiteSpace(entry.ChangedValueObjectsJson)
                ? new Dictionary<string, DigiTFactory.Libraries.SeedWorks.TacticalPatterns.IValueObject>()
                : serializer.Deserialize(entry.ChangedValueObjectsJson);

            if (changed.TryGetValue("Root", out var rootValue) && rootValue is IMessageRoot root)
            {
                product = root.Product;
                role = root.Role;
                timestamp = root.Timestamp;
            }

            if (changed.TryGetValue("Text", out var textValue) && textValue is IMessageText messageText)
            {
                text = messageText.Value;
            }

            if (changed.TryGetValue("To", out var toValue) && toValue is IAddressee changedAddressee)
            {
                addressee = changedAddressee;
            }

            if (changed.TryGetValue("Attachments", out var attValue) && attValue is IAttachmentList attachmentList)
            {
                attachments = attachmentList.Items.ToList();
            }

            if (changed.TryGetValue("Reply", out var replyValue) && replyValue is MessageReply reply)
            {
                replyTo = reply.To;
            }

            if (changed.TryGetValue("ExtendedFields", out var extValue) && extValue is IExtendedFields extended)
            {
                extendedFields = new Dictionary<string, string>(extended.Items, StringComparer.Ordinal);
            }

            if (changed.TryGetValue("ReadReceipts", out var recValue) && recValue is IReadReceipts receiptList)
            {
                receipts = receiptList.Items.ToList();
            }
        }

        var last = events.OrderBy(item => item.Version).Last();

        return new AnemicModel
        {
            Id = last.Id,
            Version = last.Version,
            CommandName = last.CommandName,
            SubjectName = last.SubjectName,
            CorrelationToken = last.CorrelationToken,
            Root = MessageRoot.CreateInstance(product, role, timestamp),
            Text = text.Length == 0 ? MessageText.Empty() : MessageText.CreateInstance(text),
            Addressee = MessageAddressee.CreateInstance(MessageAddressee.Materialize(addressee, product)),
            Attachments = MessageAttachments.CreateInstance(attachments),
            ReplyTo = replyTo,
            ExtendedFields = MessageExtendedFields.CreateInstance(extendedFields),
            ReadReceipts = receipts.Select(receipt =>
            {
                var identity = MessageReadReceipt.Identity(receipt, product);
                return MessageReadReceipt.CreateInstance(identity.Product, identity.Role, receipt.Moment);
            }).ToList()
        };
    }
}