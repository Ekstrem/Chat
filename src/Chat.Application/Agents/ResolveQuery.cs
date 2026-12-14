using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using Chat.InternalContracts.Agents;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Agents;

/// <summary>Agents.Resolve: кто сейчас стоит за тегом (product, role).</summary>
public sealed record ResolveQuery(string Product, string Role) : IRequest<AgentView?>;
