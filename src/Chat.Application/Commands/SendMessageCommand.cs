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
