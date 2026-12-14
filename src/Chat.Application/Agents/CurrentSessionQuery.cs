using Chat.Agents.Domain;
using Chat.InternalContracts.Agents;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Agents;

/// <summary>Agents.CurrentSession: активная сессия агента для push/wake-адаптера.</summary>
public sealed record CurrentSessionQuery(string Product, string Role) : IRequest<SessionView?>;
