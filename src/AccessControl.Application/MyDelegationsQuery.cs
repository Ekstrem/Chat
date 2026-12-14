using AccessControl.Domain;
using AccessControl.Domain.Implementation;
using AccessControl.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace AccessControl.Application;

/// <summary>Access.MyDelegations: делегации, выданные агенту и самим агентом.</summary>
public sealed record MyDelegationsQuery(string Product, string Role, long Now = 0)
    : IRequest<IReadOnlyList<DelegationView>>;
