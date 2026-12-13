using AccessControl.Domain.Implementation;
using AccessControl.InternalContracts;

namespace AccessControl.Application;

internal static class AccessAggregateId
{
    public static Guid For(string product, string role)
        => DeterministicId.For("agent_access", product, role);

    public static Guid ForDelegate(string @delegate)
        => AgentAccessIdentity.TryParseAgentTarget(@delegate, out var product, out var role)
            ? For(product, role)
            : DeterministicId.For("agent_access", "invalid", @delegate ?? string.Empty);
}
