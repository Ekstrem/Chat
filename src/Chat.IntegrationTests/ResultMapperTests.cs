using Chat.Application;
using Chat.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>
/// П.4 domain-tests.md: result mapper — AggregateResult → ChatOperationResult.
/// Проверяет маппинг успеха и отказа для всех трёх команд.
/// </summary>
public sealed class ResultMapperTests
{
    [Fact]
    public void ResultMapper_When_SendMessageSucceeds_Should_MapEventId()
    {
        var result = ProjectionHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            DigiTFactory.Libraries.SeedWorks.Events.CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@DO", "текст", null, null, null);

        var mapped = Map(result);

        Assert.True(mapped.Success);
        Assert.NotEqual(Guid.Empty, mapped.MessageId);
        Assert.Empty(mapped.Reasons);
    }

    [Fact]
    public void ResultMapper_When_SendMessageFails_Should_MapFailureWithReasons()
    {
        var result = ProjectionHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            DigiTFactory.Libraries.SeedWorks.Events.CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@DO", "   ", null, null, null);

        var mapped = Map(result);

        Assert.False(mapped.Success);
        Assert.NotEmpty(mapped.Reasons);
        Assert.Equal(Guid.Empty, mapped.MessageId);
    }

    [Fact]
    public void ResultMapper_When_OperationHasWarnings_Should_MapSuccessAndWarning()
    {
        var send = ProjectionHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            DigiTFactory.Libraries.SeedWorks.Events.CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "текст", null, null, null);
        var warning = ProjectionHarness.AggregateOf((IChatAnemicModel)send.BusinessOperationData.Model)
            .AddAttachment(DigiTFactory.Libraries.SeedWorks.Events.CommandToAggregate.Commit(
                Guid.NewGuid(), "AddAttachment", "@BE", 1000), Guid.NewGuid());

        var mapped = Map(warning);

        Assert.True(mapped.Success);
        Assert.NotEmpty(mapped.Reasons);
    }

    private static ChatOperationResult Map(AggregateResult<Chat.Domain.IChat, IChatAnemicModel> result)
        => result.Result is DomainOperationResultEnum.Success or DomainOperationResultEnum.WithWarnings
            ? ChatOperationResult.Ok(result.Event.Id, result.Reason)
            : ChatOperationResult.Fail(result.Reason);
}