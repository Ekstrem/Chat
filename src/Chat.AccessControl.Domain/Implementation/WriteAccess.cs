using Chat.AccessControl.Domain.Abstraction;

namespace Chat.AccessControl.Domain.Implementation;

/// <summary>Неизменяемая коллекция write-целей.</summary>
internal sealed record WriteAccess : IWriteAccess
{
    public IReadOnlyList<IAccessTarget> Targets { get; init; } = Array.Empty<IAccessTarget>();

    private WriteAccess() { }

    public static IWriteAccess CreateInstance(IEnumerable<IAccessTarget> targets)
        => new WriteAccess { Targets = targets.ToArray() };

    public static IWriteAccess Empty() => new WriteAccess();
}
