using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using Chat.Application.Commands;
using Chat.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Agents;

/// <summary>Agents.DeregisterSession; SubjectName заполняется из JWT на границе API.</summary>
public sealed record DeregisterSessionCommand(
    Guid CorrelationToken,
    string Product,
    string Role,
    string SubjectName,
    long Version = 0) : IRequest<AgentOperationResult>;

/// <summary>Снимает текущую связь через доменный агрегат и ждёт durable-publish.</summary>
public sealed class DeregisterSessionHandler :
    ICommandHandler,
    IRequestHandler<DeregisterSessionCommand, AgentOperationResult>
{
    private readonly IAggregateProvider<IAgents, IAgentsAggregate> _provider;
    private readonly IAnemicModelRepository<IAgents, IAgentAnemicModel> _repository;
    private readonly IAgentSessionRegistry _sessionRegistry;

    public DeregisterSessionHandler(
        IAggregateProvider<IAgents, IAgentsAggregate> provider,
        IAnemicModelRepository<IAgents, IAgentAnemicModel> repository,
        IAgentSessionRegistry sessionRegistry)
    {
        _provider = provider;
        _repository = repository;
        _sessionRegistry = sessionRegistry;
    }

    private IAggregateProviderWithCompletion<IAgents, IAgentsAggregate> CompletionProvider
        => _provider as IAggregateProviderWithCompletion<IAgents, IAgentsAggregate>
           ?? throw new InvalidOperationException("AggregateProvider должен поддерживать completion");

    public async Task<AgentOperationResult> Handle(
        DeregisterSessionCommand request,
        CancellationToken cancellationToken)
    {
        var existing = await _repository
            .GetByCorrelationToken(request.CorrelationToken, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return AgentOperationResult.Ok(existing.Id);
        }

        var agentId = DeterministicId.For("agent", request.Product, request.Role);
        var (aggregate, completion) = await CompletionProvider
            .GetAggregateWithCompletionAsync(agentId, cancellationToken)
            .ConfigureAwait(false);
        var (command, versionWarning) = CommandVersion.Resolve(
            aggregate.Version,
            request.CorrelationToken,
            "DeregisterSession",
            request.SubjectName,
            request.Version);

        var result = aggregate.DeregisterSession(command);
        try
        {
            await completion.ConfigureAwait(false);
        }
        catch
        {
            existing = await _repository
                .GetByCorrelationToken(request.CorrelationToken, CancellationToken.None)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                return AgentOperationResult.Ok(existing.Id);
            }

            throw;
        }

        if (result.Result is DomainOperationResultEnum.Success or DomainOperationResultEnum.WithWarnings)
        {
            await _sessionRegistry.ReleaseAsync(request.Product, request.Role, cancellationToken).ConfigureAwait(false);
            return AgentOperationResult.Ok(
                agentId,
                versionWarning is null ? result.Reason : result.Reason.Append(versionWarning));
        }
        return AgentOperationResult.Fail(result.Reason);
    }
}
