using Messages.Domain;
using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Messages.Application.Commands;

/// <summary>Команда ReadMessage: отметить сообщение прочитанным адресатом.</summary>
public sealed record ReadMessageCommand(
    Guid CorrelationToken,
    Guid MessageId,
    string Addressee) : IRequest<ChatOperationResult>;
