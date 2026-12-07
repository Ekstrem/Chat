using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.GrantReadAccess; SubjectName заполняется из JWT на границе API.</summary>
public sealed record GrantReadAccessCommand(
    Guid CorrelationToken,
    string SubjectProduct,
    string SubjectRole,
    string Target,
    long ExpiresAt,
    string SubjectName,
    ThrottleRequest? Throttle = null,
    long Version = 0) : IRequest<AccessOperationResult>, IAccessCommand;

public sealed class GrantReadAccessHandler : AccessCommandHandler<GrantReadAccessCommand>, ICommandHandler
{
    public GrantReadAccessHandler(
        IAggregateProvider<IAccessControl, IAgentAccessAggregate> provider,
        IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> repository)
        : base(provider, repository) { }

    protected override string CommandName => "GrantReadAccess";

    protected override Guid GetAggregateId(GrantReadAccessCommand request)
        => AccessAggregateId.For(request.SubjectProduct, request.SubjectRole);

    protected override AggregateResult<IAccessControl, IAgentAccessAnemicModel> Execute(
        GrantReadAccessCommand request,
        IAgentAccessAggregate aggregate,
        ICommandToAggregate command)
        => aggregate.GrantReadAccess(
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
