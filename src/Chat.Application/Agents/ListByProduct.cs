using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using Chat.InternalContracts.Agents;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Agents;

/// <summary>Agents.ListByProduct: неудалённые агенты продукта без идентификаторов сессий.</summary>
public sealed record ListByProductQuery(string Product) : IRequest<IReadOnlyList<AgentView>>;

/// <summary>Читает только MV agents; sessionId в общем списке не раскрывается.</summary>
public sealed class ListByProductHandler :
    IQueryHandler,
    IRequestHandler<ListByProductQuery, IReadOnlyList<AgentView>>
{
    private readonly IQueryableReadRepository<IAgents, AgentReadModel> _agents;

    public ListByProductHandler(IQueryableReadRepository<IAgents, AgentReadModel> agents) => _agents = agents;

    public Task<IReadOnlyList<AgentView>> Handle(
        ListByProductQuery request,
        CancellationToken cancellationToken)
    {
        var query = _agents.GetQueryable()
            .Where(agent => agent.State != AgentState.Removed.Value);
        if (!string.IsNullOrWhiteSpace(request.Product))
            query = query.Where(agent => agent.Product == request.Product);
        IReadOnlyList<AgentView> result = query
            .OrderBy(agent => agent.Role)
            .ToList()
            .Select(row => AgentViewMapper.ToAgentView(row, includeSession: false))
            .ToList();
        return Task.FromResult(result);
    }
}
