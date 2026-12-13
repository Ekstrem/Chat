using Messages.Domain.Abstraction;

namespace Messages.Domain.Implementation;

/// <summary>Адресат (product получателя, @role или ALL).</summary>
internal sealed class MessageAddresseeItem : IAddresseeItem
{
    public string Product { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;

    private MessageAddresseeItem() { }

    public static IAddresseeItem CreateInstance(string product, string role)
        => new MessageAddresseeItem { Product = product, Role = role };
}

/// <summary>Парсер и инварианты явной адресации @role[@product] / ALL[@product].</summary>
internal sealed class MessageAddressee : IAddressee
{
    public IReadOnlyList<IAddresseeItem> Items { get; init; } = Array.Empty<IAddresseeItem>();

    /// <summary>Legacy Event Store JSON: прежний массив строк to.</summary>
    public IReadOnlyList<string> To { get; init; } = Array.Empty<string>();

    private MessageAddressee() { }

    public static bool TryCreate(
        string? to,
        string senderProduct,
        out IAddressee result,
        out string reason)
    {
        result = Empty();
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(to) || string.IsNullOrWhiteSpace(senderProduct))
        {
            reason = "to: адресат и product отправителя обязательны";
            return false;
        }

        var tokens = to.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => token.Length > 0)
            .ToList();
        if (tokens.Count == 0)
        {
            reason = "to: адресат обязателен";
            return false;
        }

        var items = new List<IAddresseeItem>();
        foreach (var token in tokens)
        {
            if (token.Any(char.IsWhiteSpace))
            {
                reason = $"to: невалидный адресат '{token}' — пробелы внутри токена запрещены";
                return false;
            }

            string role;
            string product;
            if (token.Equals("ALL", StringComparison.OrdinalIgnoreCase) ||
                token.StartsWith("ALL@", StringComparison.OrdinalIgnoreCase))
            {
                var parts = token.Split('@');
                if (parts.Length > 2 || (parts.Length == 2 && string.IsNullOrWhiteSpace(parts[1])))
                {
                    reason = $"to: невалидный адресат '{token}'";
                    return false;
                }
                role = "ALL";
                product = parts.Length == 2 ? parts[1] : senderProduct;
            }
            else
            {
                var parts = token.Split('@');
                if (parts.Length is < 2 or > 3 || parts[0].Length != 0 ||
                    string.IsNullOrWhiteSpace(parts[1]) || (parts.Length == 3 && string.IsNullOrWhiteSpace(parts[2])))
                {
                    reason = $"to: невалидный адресат '{token}' — ожидается @роль[@product] или ALL[@product]";
                    return false;
                }
                role = "@" + parts[1];
                product = parts.Length == 3 ? parts[2] : senderProduct;
            }

            if (string.IsNullOrWhiteSpace(product) || product.Contains('@') || role.IndexOf('@', 1) >= 0)
            {
                reason = $"to: невалидный адресат '{token}'";
                return false;
            }

            if (!items.Any(item => string.Equals(item.Product, product, StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(item.Role, role, StringComparison.OrdinalIgnoreCase)))
            {
                items.Add(MessageAddresseeItem.CreateInstance(product, role));
            }
        }

        result = new MessageAddressee { Items = items };
        return IsValid(result, out reason);
    }

    public static bool IsValid(IAddressee addressee, out string reason)
    {
        reason = string.Empty;
        if (addressee.Items.Count == 0)
        {
            reason = "to: адресат обязателен";
            return false;
        }

        foreach (var item in addressee.Items)
        {
            if (string.IsNullOrWhiteSpace(item.Product) || string.IsNullOrWhiteSpace(item.Role) ||
                item.Product.Any(char.IsWhiteSpace) || item.Role.Any(char.IsWhiteSpace) ||
                item.Product.Contains('@') || item.Role.IndexOf('@', 1) >= 0)
            {
                reason = "to: product и role обязаны быть непустыми, без @ и пробелов внутри";
                return false;
            }
        }

        var invalidAll = addressee.Items
            .Where(item => string.Equals(item.Role, "ALL", StringComparison.OrdinalIgnoreCase))
            .Any(all => addressee.Items.Any(item => item.Product.Equals(all.Product, StringComparison.OrdinalIgnoreCase)
                                                   && !string.Equals(item.Role, "ALL", StringComparison.OrdinalIgnoreCase)));
        if (invalidAll)
        {
            reason = "to: ALL нельзя совмещать с конкретной ролью того же product";
            return false;
        }

        return true;
    }

    public static IAddressee CreateInstance(string to, string senderProduct)
        => TryCreate(to, senderProduct, out var result, out var reason)
            ? result
            : throw new ArgumentException(reason, nameof(to));

    public static IAddressee Empty() => new MessageAddressee { Items = Array.Empty<IAddresseeItem>() };

    public static IAddressee CreateInstance(IReadOnlyList<IAddresseeItem> items)
        => new MessageAddressee { Items = items };

    public static IReadOnlyList<IAddresseeItem> Materialize(IAddressee addressee, string fallbackProduct)
    {
        if (addressee.Items.Count > 0) return addressee.Items;
        if (addressee is MessageAddressee legacy && legacy.To.Count > 0 &&
            TryCreate(string.Join(" + ", legacy.To), fallbackProduct, out var parsed, out _))
        {
            return parsed.Items;
        }
        return Array.Empty<IAddresseeItem>();
    }

    public static bool IsBroadcast(IAddressee addressee)
        => addressee.Items.Any(item => string.Equals(item.Role, "ALL", StringComparison.OrdinalIgnoreCase));

    public static string Format(IAddresseeItem item)
        => string.Equals(item.Role, "ALL", StringComparison.OrdinalIgnoreCase)
            ? $"ALL@{item.Product}"
            : $"{item.Role}@{item.Product}";
}
