using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using Chat.InternalContracts.Agents;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Agents;

/// <summary>Agents.Resolve: кто сейчас стоит за тегом (product, role).</summary>
public sealed record ResolveQuery(string Product, string Role) : IRequest<AgentView?>;

/// <summary>Читает только MV agents; null означает, что активный агент не найден.</summary>
public sealed class ResolveHandler : IQueryHandler, IRequestHandler<ResolveQuery, AgentView?>
{
    private readonly IQueryableReadRepository<IAgents, AgentReadModel> _agents;

    public ResolveHandler(IQueryableReadRepository<IAgents, AgentReadModel> agents) => _agents = agents;

    public Task<AgentView?> Handle(ResolveQuery request, CancellationToken cancellationToken)
    {
        var row = _agents.GetQueryable().FirstOrDefault(agent =>
            agent.Product == request.Product
            && agent.Role == request.Role
            && agent.State != AgentState.Removed.Value);

        return Task.FromResult(row is null ? null : AgentViewMapper.ToAgentView(row, includeSession: true));
    }
}
