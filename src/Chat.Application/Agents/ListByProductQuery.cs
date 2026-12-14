using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using Chat.InternalContracts.Agents;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using MediatR;

namespace Chat.Application.Agents;

/// <summary>Agents.ListByProduct: неудалённые агенты продукта без идентификаторов сессий.</summary>
public sealed record ListByProductQuery(string Product) : IRequest<IReadOnlyList<AgentView>>;
