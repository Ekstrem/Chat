using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.DelegateTopic; AC2 проверяется над AgentAccess делегатора до доменной команды.</summary>
public sealed record DelegateTopicCommand(
    Guid CorrelationToken,
    string Delegate,
    TopicKind TopicKind,
    string TopicId,
    string TopicProduct,
    long ExpiresAt,
    string SubjectName,
    long Version = 0) : IRequest<AccessOperationResult>, IAccessCommand;

public sealed class DelegateTopicHandler : AccessCommandHandler<DelegateTopicCommand>, ICommandHandler
{
    private readonly IQueryableReadRepository<IAccessControl, AgentAccessReadModel> _access;

    public DelegateTopicHandler(
        IAggregateProvider<IAccessControl, IAgentAccessAggregate> provider,
        IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> repository,
        IQueryableReadRepository<IAccessControl, AgentAccessReadModel> access)
        : base(provider, repository)
        => _access = access;

    protected override string CommandName => "DelegateTopic";

    protected override Guid GetAggregateId(DelegateTopicCommand request)
        => AccessAggregateId.ForDelegate(request.Delegate);

    protected override Task<AccessOperationResult?> ValidateAsync(
        DelegateTopicCommand request,
        CancellationToken cancellationToken)
    {
        if (!AgentAccessIdentity.TryParseAgentTarget(request.SubjectName, out var product, out var role))
        {
            return Task.FromResult<AccessOperationResult?>(
                AccessOperationResult.Fail("AC2: SubjectName делегатора должен иметь формат @роль@product"));
        }

        // Обязательное Application-предусловие AC2: читаем именно MV делегатора,
        // а не приписываем делегат состояние делегатора.
        var delegator = _access.GetQueryable().FirstOrDefault(row =>
            row.Product == product && row.Role == role);
        var now = request.Version > 0 ? request.Version : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var verdict = AccessVerdictEvaluator.Evaluate(
            write: true,
            delegator,
            product,
            role,
            request.TopicProduct,
            topicKind: null,
            topicId: null,
            topicProduct: null,
            currentHourCount: 0,
            currentWindowCount: 0,
            now);
        return Task.FromResult<AccessOperationResult?>(verdict.Allowed
            ? null
            : AccessOperationResult.Fail($"AC2: у делегатора нет покрывающего права на тему ({verdict.Reason})"));
    }

    protected override AggregateResult<IAccessControl, IAgentAccessAnemicModel> Execute(
        DelegateTopicCommand request,
        IAgentAccessAggregate aggregate,
        ICommandToAggregate command)
        => aggregate.DelegateTopic(
            command,
            request.Delegate,
            request.TopicKind,
            request.TopicId,
            request.TopicProduct,
            request.ExpiresAt);
}
