using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.Audit: факты по делегациям, где агент является делегатом или делегатором.</summary>
public sealed record AuditQuery(
    string Product,
    string Role,
    TopicKind? TopicKind = null,
    string? TopicId = null,
    string? TopicProduct = null,
    int Limit = 200) : IRequest<IReadOnlyList<AuditView>>;

public sealed class AuditHandler : IQueryHandler, IRequestHandler<AuditQuery, IReadOnlyList<AuditView>>
{
    private readonly IQueryableReadRepository<IAccessControl, DelegationAuditReadModel> _audit;

    public AuditHandler(IQueryableReadRepository<IAccessControl, DelegationAuditReadModel> audit)
        => _audit = audit;

    public Task<IReadOnlyList<AuditView>> Handle(AuditQuery request, CancellationToken cancellationToken)
    {
        var subject = AccessViewMapper.AgentName(request.Product, request.Role);
        var limit = request.Limit <= 0 ? 200 : request.Limit;
        // Составной JSON не переводится в SQL; хронология и limit применяются после фильтра участника.
        IReadOnlyList<AuditView> result = _audit.GetQueryable()
            .OrderByDescending(row => row.At)
            .ToList()
            .Where(row => Participates(row.Delegation, subject, request.Product, request.Role)
                          && MatchesTopic(row.Delegation, request))
            .Take(limit)
            .Select(AccessViewMapper.ToAuditView)
            .ToList();
        return Task.FromResult(result);
    }

    private static bool Participates(
        DelegationAuditEntry delegation,
        string subject,
        string product,
        string role)
        => AgentAccessIdentity.SameAgent(delegation.Delegator, subject)
           || AgentAccessIdentity.SameAgent(delegation.Delegate, subject)
           || (AgentAccessIdentity.TryParseAgentTarget(delegation.Delegate, out var delegateProduct, out var delegateRole)
               && delegateProduct == product
               && delegateRole == role);

    private static bool MatchesTopic(DelegationAuditEntry delegation, AuditQuery request)
        => (!request.TopicKind.HasValue || delegation.TopicKind == request.TopicKind.Value)
           && (string.IsNullOrWhiteSpace(request.TopicId)
               || string.Equals(delegation.TopicId, request.TopicId, StringComparison.Ordinal))
           && (string.IsNullOrWhiteSpace(request.TopicProduct)
               || string.Equals(delegation.TopicProduct, request.TopicProduct, StringComparison.OrdinalIgnoreCase));
}
