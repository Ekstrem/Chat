using Messages.Domain.Abstraction;
using Messages.Domain.Specifications;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.Domain.Implementation;

/// <summary>Агрегат Message: SendMessage / AddAttachment / ReadMessage.</summary>
internal sealed class Aggregate : IChatAggregate
{
    private readonly IChatAnemicModel _model;

    private Aggregate(IChatAnemicModel model) => _model = model;

    public static Aggregate CreateInstance(IChatAnemicModel model) => new(model);

    public Guid Id => _model.Id;
    public long Version => _model.Version;
    public string CommandName => _model.CommandName;
    public string SubjectName => _model.SubjectName;
    public Guid CorrelationToken => _model.CorrelationToken;
    public IDictionary<string, IValueObject> Invariants => _model.Invariants;
    public IDictionary<string, IValueObject> GetValueObjects() => _model.GetValueObjects();

    public AggregateResult<IChat, IChatAnemicModel> SendMessage(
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
            return Fail(textReason);
        }

        if (!MessageAddressee.TryCreate(to, product, out var addressee, out var toReason))
        {
            return Fail(toReason);
        }

        var (version, versionWarning) = ResolveVersion(command);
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

        var data = BusinessOperationData<IChat, IChatAnemicModel>.Commit<IChat, IChatAnemicModel>(_model, candidate);
        var rootValidator = new MessageRootValidator();
        var textValidator = new MessageTextValidator();
        var addresseeValidator = new AddresseeValidator();
        var newMessageValidator = new NewMessageValidator();
        var secretValidator = new SecretFreeSpecification();

        return rootValidator.IsSatisfiedBy(data)
               && textValidator.IsSatisfiedBy(data)
               && addresseeValidator.IsSatisfiedBy(data)
               && newMessageValidator.IsSatisfiedBy(data)
               && secretValidator.IsSatisfiedBy(data)
            ? Success(data, versionWarning)
            : new AggregateResultException<IChat, IChatAnemicModel>(
                data, rootValidator, newMessageValidator, textValidator, addresseeValidator, secretValidator);
    }

    public AggregateResult<IChat, IChatAnemicModel> AddAttachment(ICommandToAggregate command, Guid attachmentId)
    {
        var data = BusinessOperationData<IChat, IChatAnemicModel>.Commit<IChat, IChatAnemicModel>(_model, _model);
        var existing = new ExistingMessageValidator();
        if (!existing.IsSatisfiedBy(data))
        {
            return Fail(existing.Reason);
        }

        if (attachmentId == Guid.Empty)
        {
            return Fail("attachmentId: идентификатор вложения обязателен");
        }

        var attachments = _model.Attachments.Items.Contains(attachmentId)
            ? _model.Attachments.Items
            : _model.Attachments.Items.Append(attachmentId).ToList();
        var (version, versionWarning) = ResolveVersion(command);
        var candidate = new AnemicModel
        {
            Id = _model.Id,
            Version = version,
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

        return Success(
            BusinessOperationData<IChat, IChatAnemicModel>.Commit<IChat, IChatAnemicModel>(_model, candidate),
            versionWarning);
    }

    public AggregateResult<IChat, IChatAnemicModel> ReadMessage(ICommandToAggregate command, string addressee)
    {
        var data = BusinessOperationData<IChat, IChatAnemicModel>.Commit<IChat, IChatAnemicModel>(_model, _model);
        var existing = new ExistingMessageValidator();
        if (!existing.IsSatisfiedBy(data))
        {
            return Fail(existing.Reason);
        }

        if (!MessageAddressee.TryCreate(addressee, _model.Root.Product, out var readerValue, out var readerReason) ||
            readerValue.Items.Count != 1 ||
            string.Equals(readerValue.Items[0].Role, "ALL", StringComparison.OrdinalIgnoreCase))
        {
            return Fail(string.IsNullOrWhiteSpace(readerReason)
                ? "addressee: требуется один конкретный адресат @role[@product]"
                : readerReason);
        }
        var reader = readerValue.Items[0];

        var (moment, versionWarning) = ResolveVersion(command);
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

        return Success(
            BusinessOperationData<IChat, IChatAnemicModel>.Commit<IChat, IChatAnemicModel>(_model, candidate),
            versionWarning);
    }

    private (long Version, string? Warning) ResolveVersion(ICommandToAggregate command)
    {
        var requested = command.Version > 0
            ? command.Version
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_model.Version == 0 || requested > _model.Version)
        {
            return (requested, null);
        }

        if (_model.Version == long.MaxValue)
        {
            throw new InvalidOperationException("version: достигнут максимум DTF Version, previous+1 невозможен");
        }

        var adjusted = _model.Version + 1;
        return (adjusted, $"version: входная метка {requested} не монотонна; использована {adjusted} (previous+1)");
    }

    private static AggregateResult<IChat, IChatAnemicModel> Success(
        BusinessOperationData<IChat, IChatAnemicModel> data,
        string? warning)
        => warning is null
            ? new AggregateResultSuccess<IChat, IChatAnemicModel>(data)
            : new OperationWarningResult(data, warning);

    private AggregateResult<IChat, IChatAnemicModel> Fail(string reason)
        => new FailedOperationResult(
            BusinessOperationData<IChat, IChatAnemicModel>.Commit<IChat, IChatAnemicModel>(_model, _model),
            reason);
}
