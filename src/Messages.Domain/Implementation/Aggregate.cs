using Messages.Domain.Abstraction;
using Messages.Domain.Specifications;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.Domain.Implementation;

/// <summary>Агрегат Message: SendMessage / AddAttachment / ReadMessage.</summary>
internal sealed class Aggregate : IMessagesAggregate
{
    private readonly IMessagesAnemicModel _model;

    private Aggregate(IMessagesAnemicModel model) => _model = model;

    public static Aggregate CreateInstance(IMessagesAnemicModel model) => new(model);

    public Guid Id => _model.Id;
    public long Version => _model.Version;
    public string CommandName => _model.CommandName;
    public string SubjectName => _model.SubjectName;
    public Guid CorrelationToken => _model.CorrelationToken;
    public IDictionary<string, IValueObject> Invariants => _model.Invariants;
    public IDictionary<string, IValueObject> GetValueObjects() => _model.GetValueObjects();

    public AggregateResult<IMessages, IMessagesAnemicModel> SendMessage(
        ICommandToAggregate command,
        string product,
        string role,
        string to,
        string text,
        IEnumerable<Guid>? attachments,
        Guid? replyTo,
        IReadOnlyDictionary<string, string>? extendedFields)
    {
        if (!MessageText.TryCreate(text, out var messageText, out var textReason))
        {
            throw new ArgumentException(textReason, nameof(text));
        }

        if (!MessageAddressee.TryCreate(to, product, out var addressee, out var toReason))
        {
            throw new ArgumentException(toReason, nameof(to));
        }

        var version = ResolveVersion(command);
        var candidate = new AnemicModel
        {
            Id = _model.Id == Guid.Empty ? Guid.NewGuid() : _model.Id,
            Version = version,
            CommandName = command.CommandName,
            SubjectName = command.SubjectName,
            CorrelationToken = command.CorrelationToken,
            Root = MessageRoot.CreateInstance(product, role, version),
            Text = messageText,
            Addressee = addressee,
            Attachments = MessageAttachments.CreateInstance(attachments),
            ReplyTo = replyTo,
            ExtendedFields = MessageExtendedFields.CreateInstance(extendedFields),
            ReadReceipts = Array.Empty<IReadReceipt>()
        };

        return AggregateOperation<IMessages>.Commit(_model, candidate)
            .ValidateCommand<MessageRootValidator>()
            .ValidateCommand<MessageTextValidator>()
            .ValidateCommand<AddresseeValidator>()
            .ValidateCommand<NewMessageValidator>()
            .ValidateCommand<SecretFreeSpecification>()
            .WithoutStateAssertions();
    }

    public AggregateResult<IMessages, IMessagesAnemicModel> AddAttachment(ICommandToAggregate command, Guid attachmentId)
    {
        if (!new ExistingMessageValidator().IsSatisfiedBy(CurrentData()))
        {
            throw new InvalidOperationException(new ExistingMessageValidator().Reason);
        }

        if (attachmentId == Guid.Empty)
        {
            throw new ArgumentException("attachmentId: идентификатор вложения обязателен", nameof(attachmentId));
        }

        var attachments = _model.Attachments.Items.Contains(attachmentId)
            ? _model.Attachments.Items
            : _model.Attachments.Items.Append(attachmentId).ToList();
        var candidate = new AnemicModel
        {
            Id = _model.Id,
            Version = ResolveVersion(command),
            CommandName = command.CommandName,
            SubjectName = command.SubjectName,
            CorrelationToken = command.CorrelationToken,
            Root = _model.Root,
            Text = _model.Text,
            Addressee = _model.Addressee,
            Attachments = MessageAttachments.CreateInstance(attachments),
            ReplyTo = _model.ReplyTo,
            ExtendedFields = _model.ExtendedFields,
            ReadReceipts = _model.ReadReceipts
        };

        return AggregateOperation<IMessages>.Commit(_model, candidate)
            .ValidateCommand<ExistingMessageValidator>()
            .WithoutStateAssertions();
    }

    public AggregateResult<IMessages, IMessagesAnemicModel> ReadMessage(ICommandToAggregate command, string addressee)
    {
        if (!new ExistingMessageValidator().IsSatisfiedBy(CurrentData()))
        {
            throw new InvalidOperationException(new ExistingMessageValidator().Reason);
        }

        if (!MessageAddressee.TryCreate(addressee, _model.Root.Product, out var readerValue, out var readerReason) ||
            readerValue.Items.Count != 1 ||
            string.Equals(readerValue.Items[0].Role, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                string.IsNullOrWhiteSpace(readerReason)
                    ? "addressee: требуется один конкретный адресат @role[@product]"
                    : readerReason,
                nameof(addressee));
        }
        var reader = readerValue.Items[0];

        var moment = ResolveVersion(command);
        var receipts = _model.ReadReceipts
            .Where(receipt => !(string.Equals(receipt.Product, reader.Product, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(receipt.Role, reader.Role, StringComparison.OrdinalIgnoreCase)))
            .Append(MessageReadReceipt.CreateInstance(reader.Product, reader.Role, moment))
            .ToList();
        var candidate = new AnemicModel
        {
            Id = _model.Id,
            Version = moment,
            CommandName = command.CommandName,
            SubjectName = command.SubjectName,
            CorrelationToken = command.CorrelationToken,
            Root = _model.Root,
            Text = _model.Text,
            Addressee = _model.Addressee,
            Attachments = _model.Attachments,
            ReplyTo = _model.ReplyTo,
            ExtendedFields = _model.ExtendedFields,
            ReadReceipts = receipts
        };

        return AggregateOperation<IMessages>.Commit(_model, candidate)
            .ValidateCommand<ExistingMessageValidator>()
            .WithoutStateAssertions();
    }

    private long ResolveVersion(ICommandToAggregate command)
    {
        var requested = command.Version > 0
            ? command.Version
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_model.Version == 0 || requested > _model.Version)
        {
            return requested;
        }

        if (_model.Version == long.MaxValue)
        {
            throw new InvalidOperationException("version: достигнут максимум DTF Version, previous+1 невозможен");
        }

        return _model.Version + 1;
    }

    private BusinessOperationData<IMessages, IMessagesAnemicModel> CurrentData()
        => BusinessOperationData<IMessages, IMessagesAnemicModel>.Commit<IMessages, IMessagesAnemicModel>(_model, _model);
}
