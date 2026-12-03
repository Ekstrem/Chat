using Chat.AccessControl.Domain.Abstraction;

namespace Chat.AccessControl.Domain.Implementation;

/// <summary>Управляющий правами агента.</summary>
internal sealed record AccessManager : IAccessManager
{
    public string ManagerRole { get; init; } = string.Empty;

    public long Since { get; init; }

    private AccessManager() { }

    public static IAccessManager CreateInstance(string managerRole, long since)
        => new AccessManager { ManagerRole = managerRole ?? string.Empty, Since = since };
}
