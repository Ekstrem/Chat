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
