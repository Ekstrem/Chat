using Chat.Agents.Domain.Abstraction;
using Chat.Agents.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Chat.Agents.Domain.Tests;

internal static class AgentFixture
{
    public const string Product = "Chat";
    public const string Role = "@BE";

    public static IAgentsAggregate EmptyAggregate()
        => Aggregate.CreateInstance(DefaultAnemicModel.Create(Guid.NewGuid()));

    public static IAgentsAggregate AggregateOf(IAgentAnemicModel model)
        => Aggregate.CreateInstance(model);

    public static ICommandToAggregate Command(
        string name,
        string subject = Role,
        long version = 0)
        => CommandToAggregate.Commit(Guid.NewGuid(), name, subject, version);

    public static IAgentAnemicModel Model(AggregateResult<IAgents, IAgentAnemicModel> result)
        => result.BusinessOperationData.Model;

    public static IAgentAnemicModel RegisteredModel(string sessionId = "session-1", long version = 10)
    {
        var result = EmptyAggregate().RegisterSession(
            Command("RegisterSession", version: version), Product, Role, sessionId);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        return Model(result);
    }
}
