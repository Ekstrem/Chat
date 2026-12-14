using AccessControl.Domain;
using AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace AccessControl.Application;

/// <summary>Access.RevokeDelegation; actor передаётся домену только через SubjectName.</summary>
public sealed record RevokeDelegationCommand(
    Guid CorrelationToken,
    string Delegate,
    TopicKind TopicKind,
    string TopicId,
    string TopicProduct,
    string SubjectName,
    long Version = 0) : IRequest<AccessOperationResult>, IAccessCommand;
