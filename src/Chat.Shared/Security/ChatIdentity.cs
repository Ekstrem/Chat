using System.Security.Claims;

namespace Chat.Shared.Security;

/// <summary>Идентичность из JWT; параметры запроса идентичностью не являются.</summary>
public sealed record ChatIdentity(string Product, string Role, string Kind, bool IsBypass = false)
{
    public bool IsService => string.Equals(Kind, "service", StringComparison.OrdinalIgnoreCase);
    public bool IsLm => string.Equals(Role, "@LM", StringComparison.OrdinalIgnoreCase);

    public static ChatIdentity? FromPrincipal(ClaimsPrincipal? principal, bool bypass)
    {
        if (principal?.Identity?.IsAuthenticated == true)
        {
            var product = principal.FindFirst("product")?.Value;
            var role = principal.FindFirst("role")?.Value ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var kind = principal.FindFirst("kind")?.Value ?? "agent";
            return string.IsNullOrWhiteSpace(product) || string.IsNullOrWhiteSpace(role)
                ? null
                : new ChatIdentity(product, role, kind);
        }
        return bypass ? new ChatIdentity(string.Empty, string.Empty, "bypass", true) : null;
    }

    public bool IsSameAgent(string product, string role)
        => IsBypass || (!IsService &&
                        (string.IsNullOrWhiteSpace(product) || string.Equals(Product, product, StringComparison.Ordinal))
                        && string.Equals(Role, role, StringComparison.OrdinalIgnoreCase));

    public bool CanUseProduct(string product)
        => IsBypass || IsService || IsLm || string.Equals(Product, product, StringComparison.Ordinal);
}
