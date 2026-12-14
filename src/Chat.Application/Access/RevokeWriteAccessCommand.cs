using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.RevokeWriteAccess; отзыв действует на следующую проверку.</summary>
public sealed record RevokeWriteAccessCommand(
    Guid CorrelationToken,
    string SubjectProduct,
    string SubjectRole,
    string Target,
    string SubjectName,
    long Version = 0) : IRequest<AccessOperationResult>, IAccessCommand;
