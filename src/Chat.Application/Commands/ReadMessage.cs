using Chat.Domain;
using Chat.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Commands;

/// <summary>Команда ReadMessage: отметить сообщение прочитанным адресатом.</summary>
public sealed record ReadMessageCommand(
    Guid CorrelationToken,
    Guid MessageId,
    string Addressee) : IRequest<ChatOperationResult>;

/// <summary>Обработчик ReadMessage.</summary>
public sealed class ReadMessageHandler : ICommandHandler, IRequestHandler<ReadMessageCommand, ChatOperationResult>
{
    private readonly IAggregateProvider<IChat, IChatAggregate> _provider;
    private readonly IAnemicModelRepository<IChat, IChatAnemicModel> _repository;

    public ReadMessageHandler(
        IAggregateProvider<IChat, IChatAggregate> provider,
        IAnemicModelRepository<IChat, IChatAnemicModel> repository)
    {
        _provider = provider;
        _repository = repository;
    }

    public async Task<ChatOperationResult> Handle(ReadMessageCommand request, CancellationToken cancellationToken)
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

        var command = CommandToAggregate.Commit(request.CorrelationToken, "ReadMessage", request.Addressee);
        // Analyzers.Application 0.2.0 (QG-210) не распознаёт WithCompletion в конструкторе;
        // composition root регистрирует один AggregateProvider под обоими интерфейсами.
        var provider = _provider as IAggregateProviderWithCompletion<IChat, IChatAggregate>
                       ?? throw new InvalidOperationException("AggregateProvider должен поддерживать completion.");
        var (aggregate, completion) = await provider
            .GetAggregateWithCompletionAsync(request.MessageId, cancellationToken)
            .ConfigureAwait(false);

        var result = aggregate.ReadMessage(command, request.Addressee);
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
            ? ChatOperationResult.Ok(request.MessageId, result.Reason)
            : ChatOperationResult.Fail(result.Reason);
    }
}
