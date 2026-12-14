using AccessControl.Domain;
using AccessControl.Domain.Abstraction;
using AccessControl.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace AccessControl.Application;

public sealed class CanWriteHandler : IQueryHandler, IRequestHandler<CanWriteQuery, VerdictView>
{
    private readonly IQueryableReadRepository<IAccessControl, AgentAccessReadModel> _access;

    public CanWriteHandler(IQueryableReadRepository<IAccessControl, AgentAccessReadModel> access)
        => _access = access;

    public Task<VerdictView> Handle(CanWriteQuery request, CancellationToken cancellationToken)
    {
        var row = _access.GetQueryable().FirstOrDefault(agent =>
            agent.Product == request.Product && agent.Role == request.Role);
        var now = request.RequireExactDevGrant
            ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            : request.Now > 0 ? request.Now : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return Task.FromResult(AccessVerdictEvaluator.Evaluate(
            write: true,
            row,
            request.Product,
            request.Role,
            request.Target,
            request.TopicKind,
            request.TopicId,
            request.TopicProduct,
            request.CurrentHourCount,
            request.CurrentWindowCount,
            now,
            request.RequireExactDevGrant));
    }
}
