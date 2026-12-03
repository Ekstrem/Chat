using Chat.Agents.Domain;
using Chat.InternalContracts.Agents;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Agents;

/// <summary>Agents.CurrentSession: активная сессия агента для push/wake-адаптера.</summary>
public sealed record CurrentSessionQuery(string Product, string Role) : IRequest<SessionView?>;

/// <summary>Читает только MV agents; null означает отсутствие активной сессии.</summary>
public sealed class CurrentSessionHandler : IQueryHandler, IRequestHandler<CurrentSessionQuery, SessionView?>
{
    private readonly IQueryableReadRepository<IAgents, AgentReadModel> _agents;

    public CurrentSessionHandler(IQueryableReadRepository<IAgents, AgentReadModel> agents) => _agents = agents;

    public Task<SessionView?> Handle(CurrentSessionQuery request, CancellationToken cancellationToken)
    {
        var row = _agents.GetQueryable().FirstOrDefault(agent =>
            agent.Product == request.Product && agent.Role == request.Role);
        return Task.FromResult(AgentViewMapper.ToSessionView(row));
    }
}
