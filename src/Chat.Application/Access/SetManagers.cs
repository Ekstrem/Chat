using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.SetManagers: полная замена управляющих, только владелец.</summary>
public sealed record SetManagersCommand(
    Guid CorrelationToken,
    string SubjectProduct,
    string SubjectRole,
    IEnumerable<string> Managers,
    string SubjectName,
    long Version = 0) : IRequest<AccessOperationResult>, IAccessCommand;

public sealed class SetManagersHandler : AccessCommandHandler<SetManagersCommand>, ICommandHandler
{
    public SetManagersHandler(
        IAggregateProvider<IAccessControl, IAgentAccessAggregate> provider,
        IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> repository)
        : base(provider, repository) { }

    protected override string CommandName => "SetManagers";

    protected override Guid GetAggregateId(SetManagersCommand request)
        => AccessAggregateId.For(request.SubjectProduct, request.SubjectRole);

    protected override AggregateResult<IAccessControl, IAgentAccessAnemicModel> Execute(
        SetManagersCommand request,
        IAgentAccessAggregate aggregate,
        ICommandToAggregate command)
        => aggregate.SetManagers(
            command,
            request.SubjectProduct,
            request.SubjectRole,
            request.Managers);
}
