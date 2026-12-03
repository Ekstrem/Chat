using Chat.Agents.Domain.Abstraction;

namespace Chat.Agents.Domain.Implementation;

/// <summary>Неизменяемая связь агента с одной сессией.</summary>
internal sealed record SessionBinding : ISessionBinding
{
    private SessionBinding(string sessionId, long registeredAt)
    {
        SessionId = sessionId;
        RegisteredAt = registeredAt;
    }

    /// <inheritdoc />
    public string SessionId { get; }

    /// <inheritdoc />
    public long RegisteredAt { get; }

    /// <summary>Создать связь с сессией.</summary>
    public static SessionBinding CreateInstance(string sessionId, long registeredAt)
        => new(sessionId ?? string.Empty, registeredAt);

    /// <summary>
    /// Пустое VO для DTF-диффа удаления связи; доменная модель при этом содержит null.
    /// </summary>
    internal static SessionBinding Empty { get; } = new(string.Empty, 0);
}
