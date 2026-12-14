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
