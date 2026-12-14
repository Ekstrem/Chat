using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

public sealed class RevokeDelegationHandler : AccessCommandHandler<RevokeDelegationCommand>, ICommandHandler
{
    public RevokeDelegationHandler(
        IAggregateProvider<IAccessControl, IAgentAccessAggregate> provider,
        IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> repository)
        : base(provider, repository, (request, aggregate, command) => aggregate.RevokeDelegation(
            command,
            request.Delegate,
            request.TopicKind,
            request.TopicId,
            request.TopicProduct)) { }

    protected override string CommandName => "RevokeDelegation";

    protected override Guid GetAggregateId(RevokeDelegationCommand request)
        => AccessAggregateId.ForDelegate(request.Delegate);
}
