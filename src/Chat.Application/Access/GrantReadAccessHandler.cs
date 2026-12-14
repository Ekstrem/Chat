using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

public sealed class GrantReadAccessHandler : AccessCommandHandler<GrantReadAccessCommand>, ICommandHandler
{
    public GrantReadAccessHandler(
        IAggregateProvider<IAccessControl, IAgentAccessAggregate> provider,
        IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> repository)
        : base(provider, repository, (request, aggregate, command) => aggregate.GrantReadAccess(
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
                    request.Throttle.EscalationRole))) { }

    protected override string CommandName => "GrantReadAccess";

    protected override Guid GetAggregateId(GrantReadAccessCommand request)
        => AccessAggregateId.For(request.SubjectProduct, request.SubjectRole);
}
