using Agents.Domain;
using Agents.Domain.Abstraction;
using Agents.Application.Commands;
using Agents.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Agents.Application;

/// <summary>Agents.RemoveAgent; SubjectName владельца заполняется из JWT на границе API.</summary>
public sealed record RemoveAgentCommand(
    Guid CorrelationToken,
    string Product,
    string Role,
    string SubjectName,
    long Version = 0) : IRequest<AgentOperationResult>;
