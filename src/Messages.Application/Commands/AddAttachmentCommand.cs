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
