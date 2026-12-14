using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.Domain.Abstraction;

/// <summary>
/// Контракт агрегата Message: команды канала (запись).
/// </summary>
public interface IMessagesAggregate : IAggregate<IMessages>
{
    /// <summary>Создать сообщение (SendMessage).</summary>
    AggregateResult<IMessages, IMessagesAnemicModel> SendMessage(
        ICommandToAggregate command,
        string product,
        string role,
        string to,
        string text,
        IEnumerable<Guid>? attachments,
        Guid? replyTo,
        IReadOnlyDictionary<string, string>? extendedFields);

    /// <summary>Добавить вложение (AddAttachment).</summary>
    AggregateResult<IMessages, IMessagesAnemicModel> AddAttachment(ICommandToAggregate command, Guid attachmentId);

    /// <summary>Отметить сообщение прочитанным (ReadMessage).</summary>
    AggregateResult<IMessages, IMessagesAnemicModel> ReadMessage(ICommandToAggregate command, string addressee);
}
