using Chat.Domain.Abstraction;
using Chat.IntegrationTests;
using DigiTFactory.Libraries.SeedWorks.Events;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>
/// Level 2: Product (корень идентичности агрегата) проецируется в inbox MV
/// и фильтрует строки кросс-проектно.
/// </summary>
public sealed class CrossProductProjectionTests
{
    [Fact]
    public async Task CrossProduct_SendMessage_FromTwoProducts_ToSameRole_Should_Project_Product_IntoEachInboxRow()
    {
        using var harness = new ProjectionHarness();
        var chatId = Guid.NewGuid();
        var xdiaryId = Guid.NewGuid();

        var chatMsg = ProjectionHarness.EmptyAggregate(chatId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat",
            "@BE",
            "@DO",
            "сообщение из Chat",
            null, null, null);

        var xdiaryMsg = ProjectionHarness.EmptyAggregate(xdiaryId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@AR"),
            "XDiary",
            "@AR",
            "@DO",
            "сообщение из XDiary",
            null, null, null);

        await harness.Handler.ProjectAsync(chatMsg.Event);
        await harness.Handler.ProjectAsync(xdiaryMsg.Event);

        var inbox = await harness.ReadDb.Inbox
            .Where(row => row.Role == "@DO" && (row.MessageId == chatId || row.MessageId == xdiaryId))
            .ToListAsync();

        Assert.Equal(2, inbox.Count);
        Assert.Contains(inbox, row => row.Product == "Chat" && row.MessageId == chatId);
        Assert.Contains(inbox, row => row.Product == "XDiary" && row.MessageId == xdiaryId);
    }

    [Fact]
    public async Task CrossProduct_Inbox_When_Filtered_By_Product_Should_Return_Only_Matched_Project()
    {
        using var harness = new ProjectionHarness();

        var chatEvent = ProjectionHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@LM",
            "только Chat", null, null, null);

        var xdiaryEvent = ProjectionHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@AR"),
            "XDiary", "@AR", "@LM",
            "только XDiary", null, null, null);

        await harness.Handler.ProjectAsync(chatEvent.Event);
        await harness.Handler.ProjectAsync(xdiaryEvent.Event);

        var chatOnly = await harness.ReadDb.Inbox
            .Where(row => row.Role == "@LM" && row.Product == "Chat")
            .ToListAsync();

        Assert.Single(chatOnly);
        Assert.Equal("только Chat", chatOnly[0].Text);

        var xdiaryOnly = await harness.ReadDb.Inbox
            .Where(row => row.Role == "@LM" && row.Product == "XDiary")
            .ToListAsync();

        Assert.Single(xdiaryOnly);
        Assert.Equal("только XDiary", xdiaryOnly[0].Text);
    }

    [Fact]
    public async Task CrossProduct_IdempotentReplay_When_SameEvent_ProjectedTwice_Should_Not_Duplicate_Product_Field()
    {
        using var harness = new ProjectionHarness();
        var id = Guid.NewGuid();

        var result = ProjectionHarness.EmptyAggregate(id).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@DO",
            "идемпотентность продукта", null, null, null);

        await harness.Handler.ProjectAsync(result.Event);
        await harness.Handler.ProjectAsync(result.Event);

        var inbox = await harness.ReadDb.Inbox
            .Where(row => row.MessageId == id && row.Role == "@DO")
            .ToListAsync();

        Assert.Single(inbox);
        Assert.Equal("Chat", inbox[0].Product);
    }
}