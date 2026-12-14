using AccessControl.Domain;
using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using AccessControl.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace AccessControl.Application;

/// <summary>Access.Audit: факты по делегациям, где агент является делегатом или делегатором.</summary>
public sealed record AuditQuery(
    string Product,
    string Role,
    TopicKind? TopicKind = null,
    string? TopicId = null,
    string? TopicProduct = null,
    int Limit = 200) : IRequest<IReadOnlyList<AuditView>>;
