using Chat.AccessControl.Domain.Abstraction;

namespace Chat.AccessControl.Domain.Implementation;

/// <summary>Неизменяемая коллекция read-целей.</summary>
internal sealed record ReadAccess : IReadAccess
{
    public IReadOnlyList<IAccessTarget> Targets { get; init; } = Array.Empty<IAccessTarget>();

    private ReadAccess() { }

    public static IReadAccess CreateInstance(IEnumerable<IAccessTarget> targets)
        => new ReadAccess { Targets = targets.ToArray() };

    public static IReadAccess Empty() => new ReadAccess();
}
