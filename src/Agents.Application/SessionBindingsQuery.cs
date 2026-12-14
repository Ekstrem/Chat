using Agents.InternalContracts;
using MediatR;

namespace Agents.Application;

/// <summary>Пакетный seed/resync активных сессий одного продукта (service-only).</summary>
public sealed record SessionBindingsQuery(string Product) : IRequest<IReadOnlyList<SessionView>>;
