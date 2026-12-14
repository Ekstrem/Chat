using Agents.Domain;
using Agents.Domain.Abstraction;
using Agents.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Agents.Application;

/// <summary>Agents.Resolve: кто сейчас стоит за тегом (product, role).</summary>
public sealed record ResolveQuery(string Product, string Role) : IRequest<AgentView?>;
