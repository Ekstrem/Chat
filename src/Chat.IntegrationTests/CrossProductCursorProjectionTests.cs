using Chat.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Events;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>ReadMessage проецирует независимые last_read для одинаковой роли в разных продуктах.</summary>
public sealed class CrossProductCursorProjectionTests
{
    [Fact]
    public async Task ReadMessage_When_SameRoleInTwoProducts_Should_ProjectIndependentCursors()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var chat = PostgresHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "Chat", null, null, null);
        await harness.Handler.ProjectAsync(chat.Event);
        var chatRead = Chat.Domain.Implementation.Aggregate.CreateInstance(
                (IChatAnemicModel)chat.BusinessOperationData.Model)
            .ReadMessage(CommandToAggregate.Commit(Guid.NewGuid(), "ReadMessage", "@DO", 2000), "@DO");
        await harness.Handler.ProjectAsync(chatRead.Event);

        var xdiary = PostgresHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1500),
            "XDiary", "@BE", "@DO", "XDiary", null, null, null);
        await harness.Handler.ProjectAsync(xdiary.Event);
        var xdiaryRead = Chat.Domain.Implementation.Aggregate.CreateInstance(
                (IChatAnemicModel)xdiary.BusinessOperationData.Model)
            .ReadMessage(CommandToAggregate.Commit(Guid.NewGuid(), "ReadMessage", "@DO", 2500), "@DO");
        await harness.Handler.ProjectAsync(xdiaryRead.Event);

        Assert.Equal(2, await harness.ReadDb.LastRead.CountAsync(row => row.Role == "@DO"));
        Assert.Equal(2000, await harness.ReadDb.LastRead
            .Where(row => row.Role == "@DO" && row.Product == "Chat")
            .Select(row => row.LastReadAt).SingleAsync());
        Assert.Equal(2500, await harness.ReadDb.LastRead
            .Where(row => row.Role == "@DO" && row.Product == "XDiary")
            .Select(row => row.LastReadAt).SingleAsync());
    }
}
