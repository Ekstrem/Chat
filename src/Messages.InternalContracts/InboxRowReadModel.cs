using Messages.Domain;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.InternalContracts;

/// <summary>
/// Проекция inbox (MV <c>inbox</c>): по строке на пару (адресат, сообщение).
/// Идентификатор детерминирован product+ролью+сообщением, чтобы upsert был идемпотентным.
/// </summary>
public sealed class InboxRowReadModel : IReadModel<IMessages>
{
    /// <summary>Детерминированный ключ строки.</summary>
    public Guid Id { get; set; }

    /// <summary>Роль-адресат.</summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>Проект получателя; null допустим только для исторических строк ранних версий.</summary>
    public string? Product { get; set; } = string.Empty;

    /// <summary>Штамп проекта отправителя для InboxView.</summary>
    public string? SourceProduct { get; set; }

    /// <summary>Идентификатор сообщения.</summary>
    public Guid MessageId { get; set; }

    /// <summary>Автор сообщения.</summary>
    public string From { get; set; } = string.Empty;

    /// <summary>Текст сообщения.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>Метка времени сообщения, Unix ms.</summary>
    public long Timestamp { get; set; }

    /// <summary>Версия агрегата сообщения для storeVersion/retry.</summary>
    public long Version { get; set; }

    /// <summary>Момент прочтения адресатом, Unix ms; null — не прочитано.</summary>
    public long? ReadAt { get; set; }
}