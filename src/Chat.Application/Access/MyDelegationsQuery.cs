using Chat.AccessControl.Domain;
using Chat.AccessControl.Domain.Implementation;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.MyDelegations: делегации, выданные агенту и самим агентом.</summary>
public sealed record MyDelegationsQuery(string Product, string Role, long Now = 0)
    : IRequest<IReadOnlyList<DelegationView>>;
