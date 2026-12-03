using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Agents.Domain.Abstraction;

/// <summary>Терминальное состояние и состояние связи агента с сессией.</summary>
public sealed record AgentState : IValueObject
{
    private AgentState(string value) => Value = value;

    /// <summary>Текстовое значение состояния для DTF ChangedValueObjects.</summary>
    public string Value { get; }

    /// <summary>Активной сессии нет, агент жив.</summary>
    public static AgentState Unbound { get; } = new("Unbound");

    /// <summary>Агент связан с одной активной сессией.</summary>
    public static AgentState Bound { get; } = new("Bound");

    /// <summary>Роль снята из продукта; состояние терминально.</summary>
    public static AgentState Removed { get; } = new("Removed");

    /// <inheritdoc />
    public override string ToString() => Value;
}
