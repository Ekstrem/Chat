using Agents.Domain;
using Agents.Domain.Abstraction;
using Agents.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Agents.Application;

/// <summary>Одно чтение MV agents, без N+1 CurrentSession и без Domain/Event Store.</summary>
public sealed class SessionBindingsHandler : IQueryHandler,
    IRequestHandler<SessionBindingsQuery, IReadOnlyList<SessionView>>
{
    private readonly IQueryableReadRepository<IAgents, AgentReadModel> _agents;

    public SessionBindingsHandler(IQueryableReadRepository<IAgents, AgentReadModel> agents)
        => _agents = agents;

    public Task<IReadOnlyList<SessionView>> Handle(
        SessionBindingsQuery request, CancellationToken cancellationToken)
    {
        var rows = _agents.GetQueryable()
            .Where(agent => agent.Product == request.Product
                            && agent.State == AgentState.Bound.Value
                            && agent.SessionId != null
                            && agent.RegisteredAt != null)
            .ToList();
        IReadOnlyList<SessionView> sessions = rows
            .Select(AgentViewMapper.ToSessionView)
            .OfType<SessionView>()
            .ToArray();
        return Task.FromResult(sessions);
    }
}
