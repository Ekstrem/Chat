using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.CanRead: собственный product, LM-политика, grant и активная делегация.</summary>
public sealed record CanReadQuery(
    string Product,
    string Role,
    string Target,
    TopicKind? TopicKind = null,
    string? TopicId = null,
    string? TopicProduct = null,
    int CurrentHourCount = 0,
    int CurrentWindowCount = 0,
    long Now = 0) : IRequest<VerdictView>;

public sealed class CanReadHandler : IQueryHandler, IRequestHandler<CanReadQuery, VerdictView>
{
    private readonly IQueryableReadRepository<IAccessControl, AgentAccessReadModel> _access;

    public CanReadHandler(IQueryableReadRepository<IAccessControl, AgentAccessReadModel> access)
        => _access = access;

    public Task<VerdictView> Handle(CanReadQuery request, CancellationToken cancellationToken)
    {
        var row = _access.GetQueryable().FirstOrDefault(agent =>
            agent.Product == request.Product && agent.Role == request.Role);
        var now = request.Now > 0 ? request.Now : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return Task.FromResult(AccessVerdictEvaluator.Evaluate(
            write: false,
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
