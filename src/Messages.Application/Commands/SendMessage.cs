using Messages.Domain;
using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Messages.Application.Commands;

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
    private readonly IAggregateProvider<IMessages, IMessagesAggregate> _provider;
    private readonly IAnemicModelRepository<IMessages, IMessagesAnemicModel> _repository;

    public SendMessageHandler(
        IAggregateProvider<IMessages, IMessagesAggregate> provider,
        IAnemicModelRepository<IMessages, IMessagesAnemicModel> repository)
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

        var provider = _provider as IAggregateProviderWithCompletion<IMessages, IMessagesAggregate>
                       ?? throw new InvalidOperationException("AggregateProvider должен поддерживать completion.");
        var (aggregate, completion) = await provider
            .GetAggregateWithCompletionAsync(Guid.NewGuid(), cancellationToken)
            .ConfigureAwait(false);
        var (command, versionWarning) = CommandVersion.Resolve(
            aggregate.Version, request.CorrelationToken, "SendMessage", request.Role);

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
            ? ChatOperationResult.Ok(result.Event.Id,
                versionWarning is null ? result.Reason : result.Reason.Append(versionWarning))
            : ChatOperationResult.Fail(result.Reason);
    }
}
