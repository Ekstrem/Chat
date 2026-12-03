using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Implementation;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.MyDelegations: делегации, выданные агенту и самим агентом.</summary>
public sealed record MyDelegationsQuery(string Product, string Role, long Now = 0)
    : IRequest<IReadOnlyList<DelegationView>>;

public sealed class MyDelegationsHandler :
    IQueryHandler,
    IRequestHandler<MyDelegationsQuery, IReadOnlyList<DelegationView>>
{
    private readonly IQueryableReadRepository<IAccessControl, AgentAccessReadModel> _access;

    public MyDelegationsHandler(IQueryableReadRepository<IAccessControl, AgentAccessReadModel> access)
        => _access = access;

    public Task<IReadOnlyList<DelegationView>> Handle(
        MyDelegationsQuery request,
        CancellationToken cancellationToken)
    {
        var now = request.Now > 0 ? request.Now : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var subject = AccessViewMapper.AgentName(request.Product, request.Role);
        // JSON-списки фильтруются после материализации строк; предикаты по jsonb здесь не нужны.
        IReadOnlyList<DelegationView> result = _access.GetQueryable()
            .ToList()
            .SelectMany(row => row.Delegations
                .Where(delegation =>
                    (row.Product == request.Product && row.Role == request.Role)
                    || AgentAccessIdentity.SameAgent(delegation.Delegator, subject))
                .Select(delegation => AccessViewMapper.ToDelegationView(
                    delegation,
                    AccessViewMapper.AgentName(row.Product, row.Role),
                    now)))
            .OrderByDescending(view => view.ExpiresAt)
            .ToList();
        return Task.FromResult(result);
    }
}
