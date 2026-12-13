namespace Messages.Application;

/// <summary>Синтаксис цели отделён от права: 400 — чинить запрос, 403 — запрашивать grant.</summary>
public static class AccessTargetGuard
{
    public static bool IsValid(string target)
        => IsAgentTarget(target) || IsProduct(target);

    public static bool IsProduct(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && !value.Any(char.IsWhiteSpace)
           && !value.Contains('@');

    public static bool IsAgentTarget(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsWhiteSpace)) return false;
        var separator = value.LastIndexOf('@');
        if (separator <= 0 || separator == value.Length - 1) return false;
        var role = value[..separator];
        var product = value[(separator + 1)..];
        return IsProduct(product)
               && role.Length > 1
               && role[0] == '@'
               && role.IndexOf('@', 1) < 0;
    }
}
