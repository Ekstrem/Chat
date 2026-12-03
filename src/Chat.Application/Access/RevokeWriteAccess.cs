using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.RevokeWriteAccess; отзыв действует на следующую проверку.</summary>
public sealed record RevokeWriteAccessCommand(
    Guid CorrelationToken,
    string SubjectProduct,
    string SubjectRole,
    string Target,
    string SubjectName,
    long Version = 0) : IRequest<AccessOperationResult>, IAccessCommand;

public sealed class RevokeWriteAccessHandler : AccessCommandHandler<RevokeWriteAccessCommand>, ICommandHandler
{
    public RevokeWriteAccessHandler(
        IAggregateProvider<IAccessControl, IAgentAccessAggregate> provider,
        IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> repository)
        : base(provider, repository) { }

    protected override string CommandName => "RevokeWriteAccess";

    protected override Guid GetAggregateId(RevokeWriteAccessCommand request)
        => AccessAggregateId.For(request.SubjectProduct, request.SubjectRole);

    protected override AggregateResult<IAccessControl, IAgentAccessAnemicModel> Execute(
        RevokeWriteAccessCommand request,
        IAgentAccessAggregate aggregate,
        ICommandToAggregate command)
        => aggregate.RevokeWriteAccess(command, request.SubjectProduct, request.SubjectRole, request.Target);
}
