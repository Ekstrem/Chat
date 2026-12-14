using Messages.Domain;
using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Messages.Application.Commands;

/// <summary>Команда AddAttachment: добавить вложение к существующему сообщению.</summary>
public sealed record AddAttachmentCommand(
    Guid CorrelationToken,
    Guid MessageId,
    Guid AttachmentId,
    string Role) : IRequest<ChatOperationResult>;

/// <summary>Обработчик AddAttachment.</summary>
public sealed class AddAttachmentHandler : ICommandHandler, IRequestHandler<AddAttachmentCommand, ChatOperationResult>
{
    private readonly IAggregateProvider<IMessages, IMessagesAggregate> _provider;
    private readonly IAnemicModelRepository<IMessages, IMessagesAnemicModel> _repository;

    public AddAttachmentHandler(
        IAggregateProvider<IMessages, IMessagesAggregate> provider,
        IAnemicModelRepository<IMessages, IMessagesAnemicModel> repository)
    {
        _provider = provider;
        _repository = repository;
    }

    public async Task<ChatOperationResult> Handle(AddAttachmentCommand request, CancellationToken cancellationToken)
    {
        var existing = await _repository
            .GetByCorrelationToken(request.CorrelationToken, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return ChatOperationResult.Ok(existing.Id);
        }

        var models = await _repository.GetById(request.MessageId, cancellationToken).ConfigureAwait(false);
        if (models is not { Count: > 0 })
        {
            return ChatOperationResult.NotFound($"messageId: сообщение {request.MessageId} не найдено");
        }

        var provider = _provider as IAggregateProviderWithCompletion<IMessages, IMessagesAggregate>
                       ?? throw new InvalidOperationException("AggregateProvider должен поддерживать completion.");
        var (aggregate, completion) = await provider
            .GetAggregateWithCompletionAsync(request.MessageId, cancellationToken)
            .ConfigureAwait(false);
        var (command, versionWarning) = CommandVersion.Resolve(
            aggregate.Version, request.CorrelationToken, "AddAttachment", request.Role);

        var result = aggregate.AddAttachment(command, request.AttachmentId);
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
                return ChatOperationResult.Ok(existing.Id);
            }

            throw;
        }

        return result.Result is DomainOperationResultEnum.Success or DomainOperationResultEnum.WithWarnings
            ? ChatOperationResult.Ok(request.MessageId,
                versionWarning is null ? result.Reason : result.Reason.Append(versionWarning))
            : ChatOperationResult.Fail(result.Reason);
    }
}
