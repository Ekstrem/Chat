using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.Audit: факты по делегациям, где агент является делегатом или делегатором.</summary>
public sealed record AuditQuery(
    string Product,
    string Role,
    TopicKind? TopicKind = null,
    string? TopicId = null,
    string? TopicProduct = null,
    int Limit = 200) : IRequest<IReadOnlyList<AuditView>>;
