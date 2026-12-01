using System.Linq;
using Chat.Domain.Abstraction;
using Chat.IntegrationTests;
using DigiTFactory.Libraries.SeedWorks.Events;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>
/// Команды кроме SendMessage — их проекция в MV.
/// </summary>
public sealed class NonSendCommandProjectionTests
{
    [Fact]
    public async Task AddAttachment_When_Projected_Should_UpdateMessageAttachments_And_NotTouchInbox()
    {
        using var harness = new ProjectionHarness();
        var messageId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();

        var send = ProjectionHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO",
            "сообщение с вложением", null, null, null);
        await harness.Handler.ProjectAsync(send.Event);

        var inboxCountBefore = await harness.ReadDb.Inbox
            .Where(row => row.MessageId == messageId).CountAsync();

        var afterSend = (IChatAnemicModel)send.BusinessOperationData.Model;
        var add = ProjectionHarness.AggregateOf(afterSend)
            .AddAttachment(CommandToAggregate.Commit(Guid.NewGuid(), "AddAttachment", "@BE", 2000), attachmentId);
        await harness.Handler.ProjectAsync(add.Event);

        var message = await harness.ReadDb.Messages.FindAsync(messageId);
        Assert.NotNull(message);
        Assert.Contains(attachmentId, message!.Attachments);

        var inboxCountAfter = await harness.ReadDb.Inbox
            .Where(row => row.MessageId == messageId).CountAsync();
        Assert.Equal(inboxCountBefore, inboxCountAfter);
    }
}