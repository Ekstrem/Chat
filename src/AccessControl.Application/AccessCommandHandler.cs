using AccessControl.Domain;
using AccessControl.Domain.Abstraction;
using AccessControl.Application.Commands;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace AccessControl.Application;

/// <summary>Общие метаданные команды Access-Control.</summary>
public interface IAccessCommand
{
    Guid CorrelationToken { get; }

    string SubjectName { get; }

    long Version { get; }
}

/// <summary>Единый command path: replay → домен → durable completion → результат.</summary>
public abstract class AccessCommandHandler<TCommand> :
    IRequestHandler<TCommand, AccessOperationResult>
    where TCommand : IAccessCommand, IRequest<AccessOperationResult>
{
    private readonly IAggregateProvider<IAccessControl, IAgentAccessAggregate> _provider;
    private readonly IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> _repository;

    protected AccessCommandHandler(
        IAggregateProvider<IAccessControl, IAgentAccessAggregate> provider,
        IAnemicModelRepository<IAccessControl, IAgentAccessAnemicModel> repository)
    {
        _provider = provider;
        _repository = repository;
    }

    private IAggregateProviderWithCompletion<IAccessControl, IAgentAccessAggregate> CompletionProvider
        => _provider as IAggregateProviderWithCompletion<IAccessControl, IAgentAccessAggregate>
           ?? throw new InvalidOperationException("AggregateProvider должен поддерживать completion.");

    protected abstract string CommandName { get; }

    protected abstract Guid GetAggregateId(TCommand request);

    protected abstract AggregateResult<IAccessControl, IAgentAccessAnemicModel> Execute(
        TCommand request,
        IAgentAccessAggregate aggregate,
        ICommandToAggregate command);

    protected virtual Task<AccessOperationResult?> ValidateAsync(
        TCommand request,
        CancellationToken cancellationToken)
        => Task.FromResult<AccessOperationResult?>(null);

    public async Task<AccessOperationResult> Handle(TCommand request, CancellationToken cancellationToken)
    {
        var existing = await _repository
            .GetByCorrelationToken(request.CorrelationToken, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return AccessOperationResult.Ok(existing.Id);
        }

        var validationFailure = await ValidateAsync(request, cancellationToken).ConfigureAwait(false);
        if (validationFailure is not null)
        {
            return validationFailure;
        }

        var accessId = GetAggregateId(request);
        var (aggregate, completion) = await CompletionProvider
            .GetAggregateWithCompletionAsync(accessId, cancellationToken)
            .ConfigureAwait(false);
        var (command, versionWarning) = CommandVersion.Resolve(
            aggregate.Version,
            request.CorrelationToken,
            CommandName,
            request.SubjectName,
            request.Version);

        var result = Execute(request, aggregate, command);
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
                return AccessOperationResult.Ok(existing.Id);
            }

            throw;
        }

        return result.Result is DomainOperationResultEnum.Success or DomainOperationResultEnum.WithWarnings
            ? AccessOperationResult.Ok(
                accessId,
                versionWarning is null ? result.Reason : result.Reason.Append(versionWarning))
            : AccessOperationResult.Fail(result.Reason);
    }
}
