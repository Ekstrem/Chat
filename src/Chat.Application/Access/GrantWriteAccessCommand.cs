using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.GrantWriteAccess; SubjectName заполняется из JWT на границе API.</summary>
public sealed record GrantWriteAccessCommand(
    Guid CorrelationToken,
    string SubjectProduct,
    string SubjectRole,
    string Target,
    long ExpiresAt,
    string SubjectName,
    ThrottleRequest? Throttle = null,
    long Version = 0) : IRequest<AccessOperationResult>, IAccessCommand;
