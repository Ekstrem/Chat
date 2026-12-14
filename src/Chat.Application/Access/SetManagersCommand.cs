using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.SetManagers: полная замена управляющих, только владелец.</summary>
public sealed record SetManagersCommand(
    Guid CorrelationToken,
    string SubjectProduct,
    string SubjectRole,
    IEnumerable<string> Managers,
    string SubjectName,
    long Version = 0) : IRequest<AccessOperationResult>, IAccessCommand;
