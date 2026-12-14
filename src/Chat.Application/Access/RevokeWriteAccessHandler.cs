using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

public sealed class RevokeWriteAccessHandler : AccessCommandHandler<RevokeWriteAccessCommand>, ICommandHandler
{
    public RevokeWriteAccessHandler(
        IAggregateProvider<IAccessControl, IAgentAccessAggregate> provider,
        IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> repository)
        : base(provider, repository, (request, aggregate, command) => aggregate.RevokeWriteAccess(command, request.SubjectProduct, request.SubjectRole, request.Target)) { }

    protected override string CommandName => "RevokeWriteAccess";

    protected override Guid GetAggregateId(RevokeWriteAccessCommand request)
        => AccessAggregateId.For(request.SubjectProduct, request.SubjectRole);
}
