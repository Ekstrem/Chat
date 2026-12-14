using Chat.AccessControl.Domain;
using Chat.InternalContracts.Access;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Access;

/// <summary>Access.MyRights: только активные target и текущие managers.</summary>
public sealed record MyRightsQuery(string Product, string Role) : IRequest<RightsView?>;
