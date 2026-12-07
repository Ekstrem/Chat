using Chat.AccessControl.Domain.Abstraction;

namespace Chat.AccessControl.Domain.Implementation;

internal static class AgentAccessIdentity
{
    public const string OwnerRole = "@EX";
    public const string LmRole = "@LM";

    public static bool IsProduct(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && !value.Any(char.IsWhiteSpace)
           && !value.Contains('@');

    public static bool IsRole(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && value[0] == '@'
           && value.Length > 1
           && value.IndexOf('@', 1) < 0
           && !value.Any(char.IsWhiteSpace);

    public static bool IsAgentTarget(string? value)
        => TryParseAgentTarget(value, out _, out _);

    public static bool TryParseAgentTarget(string? value, out string product, out string role)
    {
        product = string.Empty;
        role = string.Empty;
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var parts = value.Split('@');
        if (parts.Length != 3 || parts[0].Length != 0)
        {
            return false;
        }

        role = "@" + parts[1];
        product = parts[2];
        if (!IsRole(role) || !IsProduct(product))
        {
            product = string.Empty;
            role = string.Empty;
            return false;
        }

        return true;
    }

    public static bool IsManagerRole(string? value)
        => IsRole(value) || IsAgentTarget(value);

    public static bool IsOwner(string? actor)
        => string.Equals(RoleOf(actor), OwnerRole, StringComparison.OrdinalIgnoreCase);

    public static bool IsLm(string? actor)
        => string.Equals(RoleOf(actor), LmRole, StringComparison.OrdinalIgnoreCase);

    public static string RoleOf(string? actor)
    {
        if (IsRole(actor))
        {
            return actor!;
        }

        return TryParseAgentTarget(actor, out _, out var role) ? role : string.Empty;
    }

    public static bool SameAgent(string? left, string? right)
    {
        if (TryParseAgentTarget(left, out var leftProduct, out var leftRole)
            && TryParseAgentTarget(right, out var rightProduct, out var rightRole))
        {
            return string.Equals(leftProduct, rightProduct, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(leftRole, rightRole, StringComparison.OrdinalIgnoreCase);
        }

        return IsRole(left) && IsRole(right)
               && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesManager(string? actor, string managerRole)
    {
        if (IsAgentTarget(managerRole))
        {
            return SameAgent(actor, managerRole);
        }

        var actorRole = RoleOf(actor);
        return actorRole.Length > 0
               && string.Equals(actorRole, managerRole, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// AC1: правами субъекта управляют владелец, явные Managers и LM продукта субъекта.
    /// LM привязан к product субъекта (мост выдаёт LM той команды, которая просит):
    /// LM@XDiary не управляет правами субъектов в Chat. Базовая запись «@LM» (без product,
    /// создаётся вместе с агрегатом) — не явный менеджер, а ссылка на это же правило.
    /// </summary>
    public static bool IsAccessManager(IAgentAccessAnemicModel model, string? actor)
    {
        if (IsOwner(actor))
        {
            return true;
        }

        if (model.Managers.Any(manager => !IsLm(manager.ManagerRole) && MatchesManager(actor, manager.ManagerRole)))
        {
            return true;
        }

        return IsLm(actor) && IsLmOfProduct(actor, model.Root.Product);
    }

    /// <summary>Продукт инициатора: «@LM@Chat» → Chat, роль без продукта → пусто.</summary>
    public static string ProductOf(string? actor)
        => TryParseAgentTarget(actor, out var product, out _) ? product : string.Empty;

    private static bool IsLmOfProduct(string? actor, string? subjectProduct)
        => IsProduct(subjectProduct)
           && string.Equals(ProductOf(actor), subjectProduct, StringComparison.OrdinalIgnoreCase);

    public static bool IsNew(IAgentAccessAnemicModel model)
        => string.IsNullOrWhiteSpace(model.Root.Product) && string.IsNullOrWhiteSpace(model.Root.Role);

    public static string Format(IAgentAccessRoot root)
        => $"{root.Role}@{root.Product}";
}
