using AccessControl.Domain;
using AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace AccessControl.Application;

/// <summary>Access.RevokeReadAccess; отозванная цель больше не покрывает чтение.</summary>
public sealed record RevokeReadAccessCommand(
    Guid CorrelationToken,
    string SubjectProduct,
    string SubjectRole,
    string Target,
    string SubjectName,
    long Version = 0) : IRequest<AccessOperationResult>, IAccessCommand;
