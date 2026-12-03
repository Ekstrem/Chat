using Chat.Agents.Domain.Abstraction;

namespace Chat.Agents.Domain.Implementation;

/// <summary>Неизменяемый корень агента (product, role).</summary>
internal sealed record AgentRoot : IAgentRoot
{
    private AgentRoot(string product, string role)
    {
        Product = product;
        Role = role;
    }

    /// <inheritdoc />
    public string Product { get; }

    /// <inheritdoc />
    public string Role { get; }

    /// <summary>Создать корень агента.</summary>
    public static AgentRoot CreateInstance(string product, string role)
        => new(product ?? string.Empty, role ?? string.Empty);

    internal static AgentRoot Empty() => new(string.Empty, string.Empty);
}
