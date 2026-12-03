using Chat.AccessControl.Domain;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.MyRights: только активные target и текущие managers.</summary>
public sealed record MyRightsQuery(string Product, string Role) : IRequest<RightsView?>;

public sealed class MyRightsHandler : IQueryHandler, IRequestHandler<MyRightsQuery, RightsView?>
{
    private readonly IQueryableReadRepository<IAccessControl, AgentAccessReadModel> _access;

    public MyRightsHandler(IQueryableReadRepository<IAccessControl, AgentAccessReadModel> access)
        => _access = access;

    public Task<RightsView?> Handle(MyRightsQuery request, CancellationToken cancellationToken)
    {
        var row = _access.GetQueryable().FirstOrDefault(agent =>
            agent.Product == request.Product && agent.Role == request.Role);
        return Task.FromResult(row is null ? null : AccessViewMapper.ToRightsView(row));
    }
}
