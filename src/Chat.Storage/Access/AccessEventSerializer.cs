using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.CommandRepository.Postgres.Entities;
using DigiTFactory.Libraries.SeedWorks.Serialization;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Storage.Access;

/// <summary>Складывает полное состояние AgentAccess из изменённых VO упорядоченных событий.</summary>
public static class AccessEventSerializer
{
    public static IAgentAccessAnemicModel Rehydrate(
        IReadOnlyList<DomainEventEntry> events,
        IValueObjectSerializer serializer)
    {
        if (events.Count == 0)
        {
            throw new ArgumentException("Для восстановления состояния нужен хотя бы один event.", nameof(events));
        }

        IAgentAccessRoot root = AgentAccessRoot.Empty();
        IWriteAccess writeAccess = WriteAccess.Empty();
        IReadAccess readAccess = ReadAccess.Empty();
        IReadOnlyList<ITopicDelegation> delegations = Array.Empty<ITopicDelegation>();
        IReadOnlyList<IAccessManager> managers = Array.Empty<IAccessManager>();
        var ordered = events.OrderBy(item => item.Version).ToList();

        foreach (var entry in ordered)
        {
            var changed = string.IsNullOrWhiteSpace(entry.ChangedValueObjectsJson)
                ? new Dictionary<string, IValueObject>()
                : serializer.Deserialize(entry.ChangedValueObjectsJson);

            if (changed.TryGetValue("Root", out var rootValue) && rootValue is IAgentAccessRoot changedRoot)
            {
                root = changedRoot;
            }

            if (changed.TryGetValue("WriteAccess", out var writeValue) && writeValue is IWriteAccess changedWrite)
            {
                writeAccess = changedWrite;
            }

            if (changed.TryGetValue("ReadAccess", out var readValue) && readValue is IReadAccess changedRead)
            {
                readAccess = changedRead;
            }

            if (changed.TryGetValue("Delegations", out var delegationsValue)
                && delegationsValue is TopicDelegationList changedDelegations)
            {
                delegations = changedDelegations.Items;
            }

            if (changed.TryGetValue("Managers", out var managersValue)
                && managersValue is AccessManagerList changedManagers)
            {
                managers = changedManagers.Items;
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
            WriteAccess = writeAccess,
            ReadAccess = readAccess,
            Delegations = delegations,
            Managers = managers
        };
    }
}
