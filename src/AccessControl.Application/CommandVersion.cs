using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Events;

namespace AccessControl.Application.Commands;

/// <summary>Монотонная версия команды после загрузки агрегата.</summary>
public static class CommandVersion
{
    public static (ICommandToAggregate Command, string? Warning) Resolve(
        long previousVersion,
        Guid correlationToken,
        string commandName,
        string subjectName,
        long requestedVersion = 0)
    {
        var requested = requestedVersion > 0
            ? requestedVersion
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var adjusted = Math.Max(requested, previousVersion + 1);
        var command = CommandToAggregate.Commit(correlationToken, commandName, subjectName, adjusted);
        var warning = adjusted == requested
            ? null
            : $"version: входная метка {requested} не монотонна; использована {adjusted} (previous+1)";
        return (command, warning);
    }
}
