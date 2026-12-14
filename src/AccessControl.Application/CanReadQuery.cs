using AccessControl.Domain;
using AccessControl.Domain.Abstraction;
using AccessControl.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace AccessControl.Application;

/// <summary>Access.CanRead: собственный product, LM-политика, grant и активная делегация.</summary>
public sealed record CanReadQuery(
    string Product,
    string Role,
    string Target,
    TopicKind? TopicKind = null,
    string? TopicId = null,
    string? TopicProduct = null,
    int CurrentHourCount = 0,
    int CurrentWindowCount = 0,
    long Now = 0) : IRequest<VerdictView>;
