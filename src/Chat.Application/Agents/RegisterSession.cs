using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using Chat.Application.Commands;
using Chat.InternalContracts;
using Chat.InternalContracts.Agents;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Agents;

/// <summary>Agents.RegisterSession; SubjectName заполняется из JWT на границе API.</summary>
public sealed record RegisterSessionCommand(
    Guid CorrelationToken,
    string Product,
    string Role,
    string SessionId,
    string SubjectName,
    long Version = 0) : IRequest<AgentOperationResult>;

/// <summary>Загружает агрегат, выполняет доменную операцию и ждёт durable-publish.</summary>
public sealed class RegisterSessionHandler :
    ICommandHandler,
    IRequestHandler<RegisterSessionCommand, AgentOperationResult>
{
    private readonly IAggregateProvider<IAgents, IAgentsAggregate> _provider;
    private readonly IAnemicModelRepository<IAgents, IAgentAnemicModel> _repository;
    private readonly IQueryableReadRepository<IAgents, AgentReadModel> _agents;
    private readonly IAgentSessionRegistry _sessionRegistry;

    public RegisterSessionHandler(
        IAggregateProvider<IAgents, IAgentsAggregate> provider,
        IAnemicModelRepository<IAgents, IAgentAnemicModel> repository,
        IQueryableReadRepository<IAgents, AgentReadModel> agents,
        IAgentSessionRegistry sessionRegistry)
    {
        _provider = provider;
        _repository = repository;
        _agents = agents;
        _sessionRegistry = sessionRegistry;
    }

    private IAggregateProviderWithCompletion<IAgents, IAgentsAggregate> CompletionProvider
        => _provider as IAggregateProviderWithCompletion<IAgents, IAgentsAggregate>
           ?? throw new InvalidOperationException("AggregateProvider должен поддерживать completion");

    public async Task<AgentOperationResult> Handle(
        RegisterSessionCommand request,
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
        // A6 — инвариант между агрегатами: читаем активную ReadModel ДО операции агрегата.
        // Гонку двух процессов добивает частичный unique index в Read Store.
        var boundToAnotherIdentity = _agents.GetQueryable().Any(agent =>
            agent.SessionId == request.SessionId
            && agent.State == AgentState.Bound.Value
            && agent.Id != agentId);
        if (boundToAnotherIdentity)
        {
            return AgentOperationResult.Fail("session bound to another identity");
        }

        var reservation = await _sessionRegistry.TryReserveAsync(
            request.Product, request.Role, request.SessionId, cancellationToken).ConfigureAwait(false);
        if (!reservation.Reserved)
        {
            return AgentOperationResult.Fail("session bound to another identity");
        }

        try
        {
            var (aggregate, completion) = await CompletionProvider
                .GetAggregateWithCompletionAsync(agentId, cancellationToken)
                .ConfigureAwait(false);
            var (command, versionWarning) = CommandVersion.Resolve(
                aggregate.Version,
                request.CorrelationToken,
                "RegisterSession",
                request.SubjectName,
                request.Version);

            var result = aggregate.RegisterSession(
                command,
                request.Product,
                request.Role,
                request.SessionId);
            await completion.ConfigureAwait(false);

            if (result.Result is not (DomainOperationResultEnum.Success or DomainOperationResultEnum.WithWarnings))
            {
                await _sessionRegistry.RollbackAsync(
                    request.Product, request.Role, request.SessionId, reservation.PreviousSessionId, cancellationToken)
                    .ConfigureAwait(false);
                return AgentOperationResult.Fail(result.Reason);
            }
            return AgentOperationResult.Ok(
                agentId,
                versionWarning is null ? result.Reason : result.Reason.Append(versionWarning));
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

            await _sessionRegistry.RollbackAsync(
                request.Product, request.Role, request.SessionId, reservation.PreviousSessionId, CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
    }
}
