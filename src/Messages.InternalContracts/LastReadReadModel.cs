using Messages.Domain;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.InternalContracts;

/// <summary>Курсор чтения (MV <c>last_read</c>) для независимой пары (product, role).</summary>
public sealed class LastReadReadModel : IReadModel<IMessages>
{
    /// <summary>Детерминированный ключ; существующие строки сохраняют исходный Id после миграции.</summary>
    public Guid Id { get; set; }

    /// <summary>Проект; пустая строка — legacy/global режим без product-фильтра.</summary>
    public string Product { get; set; } = string.Empty;

    /// <summary>Роль, для которой хранится курсор.</summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>Последняя прочитанная метка, Unix ms; null — сообщений ещё не читали.</summary>
    public long? LastReadAt { get; set; }
}
