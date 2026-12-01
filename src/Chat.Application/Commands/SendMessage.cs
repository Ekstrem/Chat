using Chat.Domain;
using Chat.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Commands;

/// <summary>РљРѕРјР°РЅРґР° SendMessage: СЃРѕР·РґР°С‚СЊ СЃРѕРѕР±С‰РµРЅРёРµ РІ РєР°РЅР°Р»Рµ.</summary>
public sealed record SendMessageCommand(
    Guid CorrelationToken,
    string Product,
    string Role,
    string To,
    string Text,
    Guid[]? Attachments = null,
    Guid? ReplyTo = null,
    Dictionary<string, string>? ExtendedFields = null) : IRequest<ChatOperationResult>;

/// <summary>РћР±СЂР°Р±РѕС‚С‡РёРє SendMessage: Р°РіСЂРµРіР°С‚ в†’ РёРЅРІР°СЂРёР°РЅС‚С‹ в†’ СЃРѕР±С‹С‚РёРµ С‡РµСЂРµР· С€РёРЅСѓ.</summary>
public sealed class SendMessageHandler : ICommandHandler, IRequestHandler<SendMessageCommand, ChatOperationResult>
{
    private readonly IAggregateProvider<IChat, IChatAggregate> _provider;
    private readonly IAnemicModelRepository<IChat, IChatAnemicModel> _repository;

    public SendMessageHandler(
        IAggregateProvider<IChat, IChatAggregate> provider,
        IAnemicModelRepository<IChat, IChatAnemicModel> repository)
    {
        _provider = provider;
        _repository = repository;
    }

    public async Task<ChatOperationResult> Handle(SendMessageCommand request, CancellationToken cancellationToken)
    {
        var existing = await _repository
            .GetByCorrelationToken(request.CorrelationToken, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            return ChatOperationResult.Ok(existing.Id);
        }

        var command = CommandToAggregate.Commit(request.CorrelationToken, "SendMessage", request.Role);
        // Analyzers.Application 0.2.0 (QG-210) не распознаёт WithCompletion в конструкторе;
        // composition root регистрирует один AggregateProvider под обоими интерфейсами.
        var provider = _provider as IAggregateProviderWithCompletion<IChat, IChatAggregate>
                       ?? throw new InvalidOperationException("AggregateProvider должен поддерживать completion.");
        var (aggregate, completion) = await provider
            .GetAggregateWithCompletionAsync(Guid.NewGuid(), cancellationToken)
            .ConfigureAwait(false);

        var result = aggregate.SendMessage(
            command,
            request.Product,
            request.Role,
            request.To,
            request.Text,
            request.Attachments,
            request.ReplyTo,
            request.ExtendedFields);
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
            ? ChatOperationResult.Ok(result.Event.Id, result.Reason)
            : ChatOperationResult.Fail(result.Reason);
    }
}
