using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using Chat.InternalContracts.Agents;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;

namespace Chat.Storage.Agents;

/// <summary>Единый идемпотентный путь записи incremental-проекции и Rebuild.</summary>
public sealed class AgentProjectionWriter
{
    private readonly IReadModelStore<IAgents, AgentReadModel> _agents;

    public AgentProjectionWriter(IReadModelStore<IAgents, AgentReadModel> agents) => _agents = agents;

    public Task UpsertAsync(AgentReadModel row, CancellationToken cancellationToken)
        => _agents.UpsertAsync(row, cancellationToken);

    internal static AgentReadModel Build(
        Guid id,
        long version,
        IEnumerable<KeyValuePair<string, IValueObject>> values,
        AgentReadModel? existing)
    {
        var rootValue = values.FirstOrDefault(item => item.Key == "Root").Value;
        var bindingValue = values.FirstOrDefault(item => item.Key == "SessionBinding").Value;
        var stateValue = values.FirstOrDefault(item => item.Key == "State").Value;

        var root = rootValue as IAgentRoot;
        var state = (stateValue as AgentState)?.Value ?? existing?.State ?? AgentState.Unbound.Value;
        var binding = bindingValue as ISessionBinding;
        var hasBindingChange = bindingValue is ISessionBinding;

        string? sessionId;
        long? registeredAt;
        if (state != AgentState.Bound.Value)
        {
            sessionId = null;
            registeredAt = null;
        }
        else if (hasBindingChange)
        {
            sessionId = string.IsNullOrWhiteSpace(binding!.SessionId) ? null : binding.SessionId;
            registeredAt = sessionId is null ? null : binding.RegisteredAt;
        }
        else
        {
            sessionId = existing?.SessionId;
            registeredAt = existing?.RegisteredAt;
        }

        return new AgentReadModel
        {
            Id = id,
            Product = root?.Product ?? existing?.Product ?? string.Empty,
            Role = root?.Role ?? existing?.Role ?? string.Empty,
            SessionId = sessionId,
            RegisteredAt = registeredAt,
            State = state,
            Version = version
        };
    }
}
