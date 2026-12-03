using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Implementation;

/// <summary>Неизменяемое состояние AgentAccess для Full Event Sourcing.</summary>
internal sealed class AnemicModel : IAgentAccessAnemicModel
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public long Version { get; init; }

    public string CommandName { get; init; } = string.Empty;

    public string SubjectName { get; init; } = string.Empty;

    public Guid CorrelationToken { get; init; }

    public IAgentAccessRoot Root { get; init; } = AgentAccessRoot.Empty();

    public IWriteAccess WriteAccess { get; init; } = Implementation.WriteAccess.Empty();

    public IReadAccess ReadAccess { get; init; } = Implementation.ReadAccess.Empty();

    public IReadOnlyList<ITopicDelegation> Delegations { get; init; } = Array.Empty<ITopicDelegation>();

    public IReadOnlyList<IAccessManager> Managers { get; init; } = Array.Empty<IAccessManager>();

    public IDictionary<string, IValueObject> Invariants => GetValueObjects();

    public IDictionary<string, IValueObject> GetValueObjects()
        => new Dictionary<string, IValueObject>(StringComparer.Ordinal)
        {
            ["Root"] = Root,
            ["WriteAccess"] = WriteAccess,
            ["ReadAccess"] = ReadAccess,
            ["Delegations"] = new TopicDelegationList(Delegations),
            ["Managers"] = new AccessManagerList(Managers)
        };

    public static AnemicModel Create(Guid id) => new() { Id = id };
}
