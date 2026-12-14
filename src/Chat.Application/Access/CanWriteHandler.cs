using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

public sealed class CanWriteHandler : IQueryHandler, IRequestHandler<CanWriteQuery, VerdictView>
{
    private readonly IQueryableReadRepository<IAccessControl, AgentAccessReadModel> _access;

    public CanWriteHandler(IQueryableReadRepository<IAccessControl, AgentAccessReadModel> access)
        => _access = access;

    public Task<VerdictView> Handle(CanWriteQuery request, CancellationToken cancellationToken)
    {
        var row = _access.GetQueryable().FirstOrDefault(agent =>
            agent.Product == request.Product && agent.Role == request.Role);
        var now = request.Now > 0 ? request.Now : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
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
            now));
    }
}
