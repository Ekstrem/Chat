using Chat.Agents.Domain.Abstraction;
using Chat.InternalContracts.Agents;

namespace Chat.Application.Agents;

/// <summary>Единый маппинг MV agents в публичные DTO запросов.</summary>
internal static class AgentViewMapper
{
    public static AgentView ToAgentView(AgentReadModel row, bool includeSession)
    {
        var registered = IsRegistered(row);
        return new AgentView
        {
            Product = row.Product,
            Role = row.Role,
            Registered = registered,
            SessionId = includeSession && registered ? row.SessionId : null,
            RegisteredAt = registered ? row.RegisteredAt : null
        };
    }

    public static SessionView? ToSessionView(AgentReadModel? row)
        => row is not null && IsRegistered(row)
            ? new SessionView
            {
                Product = row.Product,
                Role = row.Role,
                SessionId = row.SessionId!,
                RegisteredAt = row.RegisteredAt!.Value
            }
            : null;

    private static bool IsRegistered(AgentReadModel row)
        => row.State == AgentState.Bound.Value
           && !string.IsNullOrWhiteSpace(row.SessionId)
           && row.RegisteredAt.HasValue;
}
