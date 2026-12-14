using Agents.Domain;
using Agents.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Agents.Application;

/// <summary>Agents.CurrentSession: активная сессия агента для push/wake-адаптера.</summary>
public sealed record CurrentSessionQuery(string Product, string Role) : IRequest<SessionView?>;
