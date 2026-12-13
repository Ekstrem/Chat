using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

[assembly: InternalsVisibleTo("Chat.Api")]

namespace Messages.Application;

/// <summary>Результат команды канала: подтверждение отправки либо причина отказа.</summary>
public sealed class ChatOperationResult
{
    private ChatOperationResult(bool success, Guid messageId, IReadOnlyList<string> reasons, bool isNotFound = false)
    {
        Success = success;
        MessageId = messageId;
        Reasons = reasons;
        IsNotFound = isNotFound;
    }

    /// <summary>Операция выполнена.</summary>
    public bool Success { get; }

    /// <summary>Идентификатор сообщения (при успехе).</summary>
    public Guid MessageId { get; }

    /// <summary>Причины отказа или предупреждения успешной операции.</summary>
    public IReadOnlyList<string> Reasons { get; }

    /// <summary>Внутренний маркер отсутствия сообщения; не входит в JSON-контракт.</summary>
    [JsonIgnore]
    public bool IsNotFound { get; }

    /// <summary>Успешный результат, возможно с corrective warnings.</summary>
    public static ChatOperationResult Ok(Guid messageId, IEnumerable<string>? warnings = null)
        => new(true, messageId, warnings?.Where(reason => !string.IsNullOrWhiteSpace(reason)).ToList()
                              ?? (IReadOnlyList<string>)Array.Empty<string>());

    /// <summary>Сообщение не найдено.</summary>
    public static ChatOperationResult NotFound(string reason)
        => new(false, Guid.Empty, new[] { reason }, isNotFound: true);

    /// <summary>Отказ с причинами.</summary>
    public static ChatOperationResult Fail(IEnumerable<string> reasons)
        => new(false, Guid.Empty, reasons.Where(reason => !string.IsNullOrWhiteSpace(reason)).ToList());

    /// <summary>Отказ с одной причиной.</summary>
    public static ChatOperationResult Fail(string reason) => Fail(new[] { reason });
}
