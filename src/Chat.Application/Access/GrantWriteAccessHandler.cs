using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

public sealed class GrantWriteAccessHandler : AccessCommandHandler<GrantWriteAccessCommand>, ICommandHandler
{
    public GrantWriteAccessHandler(
        IAggregateProvider<IAccessControl, IAgentAccessAggregate> provider,
        IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> repository)
        : base(provider, repository) { }

    protected override string CommandName => "GrantWriteAccess";

    protected override Guid GetAggregateId(GrantWriteAccessCommand request)
        => AccessAggregateId.For(request.SubjectProduct, request.SubjectRole);

    protected override AggregateResult<IAccessControl, IAgentAccessAnemicModel> Execute(
        GrantWriteAccessCommand request,
        IAgentAccessAggregate aggregate,
        ICommandToAggregate command)
        => aggregate.GrantWriteAccess(
            command,
            request.SubjectProduct,
            request.SubjectRole,
            request.Target,
            request.ExpiresAt,
            request.Throttle is null
                ? null
                : global::Chat.AccessControl.Domain.Implementation.Throttle.CreateInstance(
                    request.Throttle.MaxPerHour,
                    request.Throttle.MaxPerWindow,
                    request.Throttle.WindowMs,
                    request.Throttle.EscalationRole));
}
