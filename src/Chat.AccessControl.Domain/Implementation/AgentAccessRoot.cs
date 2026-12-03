using Chat.AccessControl.Domain.Abstraction;

namespace Chat.AccessControl.Domain.Implementation;

/// <summary>Корень AgentAccess: (product, role).</summary>
internal sealed record AgentAccessRoot : IAgentAccessRoot
{
    public string Product { get; init; } = string.Empty;

    public string Role { get; init; } = string.Empty;

    private AgentAccessRoot() { }

    public static IAgentAccessRoot CreateInstance(string product, string role)
        => new AgentAccessRoot { Product = product ?? string.Empty, Role = role ?? string.Empty };

    public static IAgentAccessRoot Empty() => CreateInstance(string.Empty, string.Empty);
}
