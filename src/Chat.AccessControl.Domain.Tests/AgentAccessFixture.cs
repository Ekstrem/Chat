using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;

namespace Chat.AccessControl.Domain.Tests;

internal static class AgentAccessFixture
{
    public const string Product = "Chat";
    public const string Role = "@BE";
    public const string WriteTarget = "@DO@XDiary";
    public const string Delegate = "@DO@XDiary";
    public const string Delegator = "@TL@Chat";

    public static IAgentAccessAggregate Empty()
        => Aggregate.CreateInstance(DefaultAnemicModel.Create(Guid.NewGuid()));

    public static IAgentAccessAggregate Next(
        AggregateResult<IAccessControl, IAgentAccessAnemicModel> result)
        => Aggregate.CreateInstance(Model(result));

    public static IAgentAccessAnemicModel Model(
        AggregateResult<IAccessControl, IAgentAccessAnemicModel> result)
        => result.BusinessOperationData.Model;

    public static ICommandToAggregate Command(string name, string actor, long version)
        => CommandToAggregate.Commit(Guid.NewGuid(), name, actor, version);

    public static AggregateResult<IAccessControl, IAgentAccessAnemicModel> GrantedWrite(
        string actor = "@EX@Chat",
        long version = 1_000,
        long expiresAt = 5_000)
        => Empty().GrantWriteAccess(
            Command("GrantWriteAccess", actor, version),
            Product,
            Role,
            WriteTarget,
            expiresAt);

    /// <summary>Прод-профиль @DO@Chat до AC3 (ES, DO 9d9756b0): write-цель без срока
    /// (expiresAt=0), ReadAccess пуст, базовые менеджеры. Так агрегат рехидрируется из ES.</summary>
    public static IAgentAccessAggregate LegacyAggregateWithWriteTargetWithoutExpiry()
    {
        var granted = Model(GrantedWrite());
        return Aggregate.CreateInstance(new AnemicModel
        {
            Id = granted.Id,
            Version = granted.Version,
            CommandName = granted.CommandName,
            SubjectName = granted.SubjectName,
            CorrelationToken = granted.CorrelationToken,
            Root = granted.Root,
            WriteAccess = Implementation.WriteAccess.CreateInstance(new[]
            {
                AccessTarget.CreateInstance(WriteTarget, granted.Version, 0, null, null)
            }),
            ReadAccess = Implementation.ReadAccess.Empty(),
            Delegations = granted.Delegations,
            Managers = granted.Managers
        });
    }

    /// <summary>
    /// Тот же профиль, но коллекция WriteAccess ПЕРЕСТРОЕНА: записи — новые экземпляры
    /// с теми же значениями (как после рехидрации из ES или Where/ToArray в GrantCandidate).
    /// </summary>
    public static IAgentAccessAggregate LegacyAggregateWithRebuiltWriteTargetsWithoutExpiry()
    {
        var source = Model(GrantedWrite());
        var legacyTarget = AccessTarget.CreateInstance(WriteTarget, source.Version, 0, null, null);
        // Коллекция перестроена: новая запись с теми же значениями, что была бы в агрегате.
        var rebuilt = new[] { legacyTarget }
            .Select(target => AccessTarget.CreateInstance(target.Target, target.GrantedAt, target.ExpiresAt, target.RevokedAt, target.Throttle))
            .ToArray();
        return Aggregate.CreateInstance(new AnemicModel
        {
            Id = Guid.NewGuid(),
            Version = source.Version,
            CommandName = source.CommandName,
            SubjectName = source.SubjectName,
            CorrelationToken = source.CorrelationToken,
            Root = source.Root,
            WriteAccess = Implementation.WriteAccess.CreateInstance(rebuilt),
            ReadAccess = Implementation.ReadAccess.Empty(),
            Delegations = source.Delegations,
            Managers = source.Managers
        });
    }

    public static AggregateResult<IAccessControl, IAgentAccessAnemicModel> Delegated(
        string actor = Delegator,
        long version = 1_000,
        long expiresAt = 5_000,
        TopicKind topicKind = TopicKind.Card)
        => Empty().DelegateTopic(
            Command("DelegateTopic", actor, version),
            Delegate,
            topicKind,
            "BE-170",
            "Chat",
            expiresAt);
}
