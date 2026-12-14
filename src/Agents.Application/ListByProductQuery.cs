using Agents.Domain;
using Agents.Domain.Abstraction;
using Agents.InternalContracts;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Agents.Application;

/// <summary>Agents.ListByProduct: неудалённые агенты продукта без идентификаторов сессий.</summary>
public sealed record ListByProductQuery(string Product) : IRequest<IReadOnlyList<AgentView>>;
