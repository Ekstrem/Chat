namespace Agents.Storage;

/// <summary>Невозможно продолжить Last-Event-ID; клиент обязан сделать resync.</summary>
public sealed class UnknownRegistryCursorException : Exception
{
    public UnknownRegistryCursorException(string cursor)
        : base($"Last-Event-ID не найден в registry log Agents: {cursor}") { }
}
