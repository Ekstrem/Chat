using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.Application.Commands;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Общие метаданные команды Access-Control.</summary>
public interface IAccessCommand
{
    Guid CorrelationToken { get; }

    string SubjectName { get; }

    long Version { get; }
}
