using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.RevokeReadAccess; отозванная цель больше не покрывает чтение.</summary>
public sealed record RevokeReadAccessCommand(
    Guid CorrelationToken,
    string SubjectProduct,
    string SubjectRole,
    string Target,
    string SubjectName,
    long Version = 0) : IRequest<AccessOperationResult>, IAccessCommand;

public sealed class RevokeReadAccessHandler : AccessCommandHandler<RevokeReadAccessCommand>, ICommandHandler
{
    public RevokeReadAccessHandler(
        IAggregateProvider<IAccessControl, IAgentAccessAggregate> provider,
        IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> repository)
        : base(provider, repository) { }

    protected override string CommandName => "RevokeReadAccess";

    protected override Guid GetAggregateId(RevokeReadAccessCommand request)
        => AccessAggregateId.For(request.SubjectProduct, request.SubjectRole);

    protected override AggregateResult<IAccessControl, IAgentAccessAnemicModel> Execute(
        RevokeReadAccessCommand request,
        IAgentAccessAggregate aggregate,
        ICommandToAggregate command)
        => aggregate.RevokeReadAccess(command, request.SubjectProduct, request.SubjectRole, request.Target);
}
