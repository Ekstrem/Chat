using System.Collections.Concurrent;
using Messages.Domain;
using Messages.Domain.Abstraction;
using Messages.Domain.Implementation;
using Messages.InternalContracts;
using Messages.InternalContracts.Observability;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Messages.Storage;

/// <summary>Incremental-проектор доменных событий в MV messages/inbox/last_read.</summary>
public sealed class MessageEventHandler : IDomainEventHandler<IMessages>, IObserver<IDomainEvent<IMessages>>
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MessageEventHandler> _logger;
    private readonly ConcurrentDictionary<Guid, Task> _pending = new();

    public MessageEventHandler(IServiceScopeFactory scopeFactory, ILogger<MessageEventHandler> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public void OnCompleted() { }

    public void OnError(Exception error)
        => _logger.LogError(error, "Ошибка в потоке доменных событий Chat.");

    public void OnNext(IDomainEvent<IMessages> domainEvent)
    {
        var id = Guid.NewGuid();
        var projection = ProjectSafelyAsync(domainEvent);
        _pending[id] = projection;
        _ = projection.ContinueWith(
            completed => _pending.TryRemove(id, out _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Дождаться запущенных async-проекций (graceful shutdown/test host).</summary>
    public Task WaitForIdleAsync() => Task.WhenAll(_pending.Values);

    /// <summary>Спроецировать событие; ошибка пробрасывается для retry/Rebuild.</summary>
    public async Task ProjectAsync(IDomainEvent<IMessages> domainEvent)
    {
        var stage = "start";
        using var measurement = DependencyMetrics.StartConsumer(domainEvent.Command.CommandName, "messages.projection");
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var provider = scope.ServiceProvider;
            var messageReader = provider.GetRequiredService<IReadRepository<IMessages, MessageReadModel>>();
            var writer = provider.GetRequiredService<MessageProjectionWriter>();

            stage = "load";
            var commandName = domainEvent.Command.CommandName;
            var version = domainEvent.Command.Version;
            var existing = await messageReader.GetByIdAsync(domainEvent.Id, CancellationToken.None).ConfigureAwait(false);
            if (existing is not null && existing.Version >= version)
            {
                measurement.Success();
                return;
            }

            stage = "build";
            var row = BuildMessage(domainEvent, existing);
            stage = "atomic-upsert";
            await writer.UpsertAsync(row, commandName, CancellationToken.None).ConfigureAwait(false);
            measurement.Success();
        }
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Не удалось спроецировать событие {CommandName} агрегата {AggregateId} на этапе {Stage}.",
                domainEvent.Command.CommandName,
                domainEvent.Id,
                stage);
            throw;
        }
    }

    private async Task ProjectSafelyAsync(IDomainEvent<IMessages> domainEvent)
    {
        try
        {
            await ProjectAsync(domainEvent).ConfigureAwait(false);
        }
        catch
        {
            // InMemory EventBus не имеет redelivery; ошибка уже залогирована.
            // Durable-событие остаётся в Event Store и восстанавливается retry/Rebuild.
        }
    }

    private static MessageReadModel BuildMessage(IDomainEvent<IMessages> domainEvent, MessageReadModel? existing)
    {
        var values = domainEvent.ChangedValueObjects;
        var root = values.TryGetValue("Root", out var rootValue) ? rootValue as IMessageRoot : null;
        var text = values.TryGetValue("Text", out var textValue) ? textValue as IMessageText : null;
        var addressee = values.TryGetValue("To", out var toValue) ? toValue as IAddressee : null;
        var attachments = values.TryGetValue("Attachments", out var attachmentValue) ? attachmentValue as IAttachmentList : null;
        var extended = values.TryGetValue("ExtendedFields", out var extendedValue) ? extendedValue as IExtendedFields : null;
        var receipts = values.TryGetValue("ReadReceipts", out var receiptsValue)
            ? (receiptsValue as IReadReceipts)?.Items
            : null;
        var reply = values.TryGetValue("Reply", out var replyValue) ? replyValue as MessageReply : null;
        var now = DateTimeOffset.UtcNow.ToString("o");
        var product = root?.Product ?? existing?.Product ?? string.Empty;
        var targets = addressee is null ? null : MessageAddressee.Materialize(addressee, product);

        return new MessageReadModel
        {
            Id = domainEvent.Id,
            Product = product,
            Role = root?.Role ?? existing?.Role ?? string.Empty,
            Timestamp = root?.Timestamp ?? existing?.Timestamp ?? domainEvent.Command.Version,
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
            Version = domainEvent.Command.Version,
            CreatedAt = existing?.CreatedAt ?? now,
            UpdatedAt = now
        };
    }
}
