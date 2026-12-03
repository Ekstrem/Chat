using Chat.Agents.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Agents.Domain.Implementation;

/// <summary>Пустая модель агента до его первой регистрации.</summary>
internal sealed class DefaultAnemicModel : IAgentAnemicModel
{
    public Guid Id { get; init; }

    public long Version { get; init; }

    public string CommandName { get; init; } = string.Empty;

    public string SubjectName { get; init; } = string.Empty;

    public Guid CorrelationToken { get; init; }

    public IAgentRoot Root { get; init; } = AgentRoot.Empty();

    public ISessionBinding? SessionBinding { get; init; }

    public AgentState State { get; init; } = AgentState.Unbound;

    public IDictionary<string, IValueObject> Invariants => GetValueObjects();

    public IDictionary<string, IValueObject> GetValueObjects()
        => new Dictionary<string, IValueObject>(StringComparer.Ordinal);

    /// <summary>Создать пустую модель с заданным идентификатором.</summary>
    public static DefaultAnemicModel Create(Guid id) => new() { Id = id };
}
