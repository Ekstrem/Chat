using AccessControl.Domain;
using AccessControl.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace AccessControl.Application;

/// <summary>Access.MyRights: только активные target и текущие managers.</summary>
public sealed record MyRightsQuery(string Product, string Role) : IRequest<RightsView?>;
