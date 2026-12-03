using Chat.Agents.Domain.Abstraction;
using Chat.Agents.Domain.Implementation;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Storage.Agents;

/// <summary>Складывает полное состояние Agent из изменённых VO упорядоченных событий.</summary>
public static class AgentEventSerializer
{
    public static IAgentAnemicModel Rehydrate(
        IReadOnlyList<DomainEventEntry> events,
        IValueObjectSerializer serializer)
    {
        if (events.Count == 0)
        {
            throw new ArgumentException("Для восстановления состояния нужен хотя бы один event.", nameof(events));
        }

        IAgentRoot root = AgentRoot.Empty();
        ISessionBinding? binding = null;
        var state = AgentState.Unbound;
        var ordered = events.OrderBy(item => item.Version).ToList();

        foreach (var entry in ordered)
        {
            var changed = string.IsNullOrWhiteSpace(entry.ChangedValueObjectsJson)
                ? new Dictionary<string, IValueObject>()
                : serializer.Deserialize(entry.ChangedValueObjectsJson);

            if (changed.TryGetValue("Root", out var rootValue) && rootValue is IAgentRoot changedRoot)
            {
                root = changedRoot;
            }

            if (changed.TryGetValue("SessionBinding", out var bindingValue)
                && bindingValue is ISessionBinding changedBinding)
            {
                binding = string.IsNullOrWhiteSpace(changedBinding.SessionId) ? null : changedBinding;
            }

            if (changed.TryGetValue("State", out var stateValue) && stateValue is AgentState changedState)
            {
                state = changedState;
            }
        }

        var last = ordered[^1];
        return new AnemicModel
        {
            Id = last.Id,
            Version = last.Version,
            CommandName = last.CommandName,
            SubjectName = last.SubjectName,
            CorrelationToken = last.CorrelationToken,
            Root = root,
            SessionBinding = binding,
            State = state
        };
    }
}
