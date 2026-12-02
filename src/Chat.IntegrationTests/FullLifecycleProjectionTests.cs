using Chat.Domain.Abstraction;
using Chat.IntegrationTests;
using DigiTFactory.Libraries.SeedWorks.Events;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>
/// QG-704: полный lifecycle Command → Event Store → replay → projection → Query.
/// Каждое изменение агрегата проецируется во все три MV.
/// </summary>
public sealed class FullLifecycleProjectionTests
{
    [Fact]
    public async Task FullLifecycle_SendMessage_Then_AddAttachment_Then_ReadMessage_Should_ProjectAllMvs()
    {
        using var harness = new ProjectionHarness();
        var messageId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();

        // 1. SendMessage
        var send = ProjectionHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO + @TE",
            "жизненный цикл сообщения",
            null, null, new Dictionary<string, string> { ["priority"] = "high" });
        await harness.Handler.ProjectAsync(send.Event);

        // 2. AddAttachment
        var afterSend = (IChatAnemicModel)send.BusinessOperationData.Model;
        var addAttachment = ProjectionHarness.AggregateOf(afterSend)
            .AddAttachment(CommandToAggregate.Commit(Guid.NewGuid(), "AddAttachment", "@BE", 2000), attachmentId);
        await harness.Handler.ProjectAsync(addAttachment.Event);

        // 3. ReadMessage (один адресат из двух)
        var afterAttach = (IChatAnemicModel)addAttachment.BusinessOperationData.Model;
        var read = ProjectionHarness.AggregateOf(afterAttach)
            .ReadMessage(CommandToAggregate.Commit(Guid.NewGuid(), "ReadMessage", "@DO", 3000), "@DO");
        await harness.Handler.ProjectAsync(read.Event);

        // MV messages: полное состояние
        var message = await harness.ReadDb.Messages.SingleAsync(row => row.Id == messageId);
        Assert.Equal("Chat", message.Product);
        Assert.Equal("@BE", message.Role);
        Assert.Equal(new[] { "@DO", "@TE" }, message.To.Select(item => item.Role).ToArray());
        Assert.Equal("жизненный цикл сообщения", message.Text);
        Assert.Contains(attachmentId, message.Attachments);
        Assert.Equal("high", message.ExtendedFields["priority"]);
        var receipt = Assert.Single(message.ReadReceipts);
        Assert.Equal("@DO", receipt.Role);
        Assert.Equal(3000, receipt.Moment);

        // MV inbox: по строке на адресата
        var inboxRows = await harness.ReadDb.Inbox
            .Where(row => row.MessageId == messageId)
            .OrderBy(row => row.Role)
            .ToListAsync();
        Assert.Equal(2, inboxRows.Count);
        Assert.Equal("@DO", inboxRows[0].Role);
        Assert.Equal("@TE", inboxRows[1].Role);
        // @DO прочитал, @TE — нет
        Assert.Equal(3000, inboxRows[0].ReadAt);
        Assert.Null(inboxRows[1].ReadAt);

        // MV last_read: курсор @DO сдвинут
        var cursor = await harness.ReadDb.LastRead.SingleAsync(row => row.Role == "@DO");
        Assert.Equal(3000, cursor.LastReadAt);
    }
}