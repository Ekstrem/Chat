using AccessControl.Domain;
using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using AccessControl.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace AccessControl.Application;

/// <summary>Access.DelegateTopic; AC2 проверяется над AgentAccess делегатора до доменной команды.</summary>
public sealed record DelegateTopicCommand(
    Guid CorrelationToken,
    string Delegate,
    TopicKind TopicKind,
    string TopicId,
    string TopicProduct,
    long ExpiresAt,
    string SubjectName,
    long Version = 0) : IRequest<AccessOperationResult>, IAccessCommand;
