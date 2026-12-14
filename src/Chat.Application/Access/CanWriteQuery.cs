using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.CanWrite: deny-by-default вердикт адресации над MV agent_access.</summary>
public sealed record CanWriteQuery(
    string Product,
    string Role,
    string Target,
    TopicKind? TopicKind = null,
    string? TopicId = null,
    string? TopicProduct = null,
    int CurrentHourCount = 0,
    int CurrentWindowCount = 0,
    long Now = 0) : IRequest<VerdictView>;
