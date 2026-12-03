using Chat.Agents.Domain;
using Chat.Agents.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.InternalContracts.Agents;

/// <summary>Материализованное представление текущего состояния агента.</summary>
public sealed class AgentReadModel : IReadModel<IAgents>
{
    /// <summary>Детерминированный идентификатор пары (product, role).</summary>
    public Guid Id { get; set; }

    /// <summary>Продукт, в котором существует роль.</summary>
    public string Product { get; set; } = string.Empty;

    /// <summary>Тег роли агента.</summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>Текущая сессия; null для Unbound и Removed.</summary>
    public string? SessionId { get; set; }

    /// <summary>Метка регистрации текущей сессии, Unix ms.</summary>
    public long? RegisteredAt { get; set; }

    /// <summary>Bound, Unbound или Removed.</summary>
    public string State { get; set; } = AgentState.Unbound.Value;

    /// <summary>Версия последнего применённого события для идемпотентной проекции.</summary>
    public long Version { get; set; }
}
