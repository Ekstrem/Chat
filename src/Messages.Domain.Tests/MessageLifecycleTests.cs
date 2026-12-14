using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Messages.Domain.Tests;

/// <summary>Инварианты AddAttachment и ReadMessage.</summary>
public sealed class MessageLifecycleTests
{
    [Fact]
    public void AddAttachment_When_ExistingMessage_Should_AddAttachment()
    {
        var aggregate = MessageFixture.ExistingMessage();
        var attachmentId = Guid.NewGuid();

        var result = aggregate.AddAttachment(MessageFixture.Command("AddAttachment", 2), attachmentId);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var model = (IMessagesAnemicModel)result.BusinessOperationData.Model;
        Assert.Contains(attachmentId, model.Attachments.Items);
    }

    [Fact]
    public void AddAttachment_When_Duplicate_Should_NotDuplicate()
    {
        var aggregate = MessageFixture.ExistingMessage();
        var attachmentId = Guid.NewGuid();

        aggregate.AddAttachment(MessageFixture.Command("AddAttachment", 2), attachmentId);
        var result = aggregate.AddAttachment(MessageFixture.Command("AddAttachment", 3), attachmentId);

        var model = (IMessagesAnemicModel)result.BusinessOperationData.Model;
        Assert.Single(model.Attachments.Items);
    }

    [Fact]
    public void AddAttachment_When_EmptyAggregate_Should_Reject()
    {
        var result = MessageFixture.EmptyAggregate()
            .AddAttachment(MessageFixture.Command("AddAttachment"), Guid.NewGuid());

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("не найдено", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadMessage_When_ValidAddressee_Should_AddReceipt()
    {
        var result = MessageFixture.ExistingMessage()
            .ReadMessage(MessageFixture.Command("ReadMessage", 5), "@DO");

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var model = (IMessagesAnemicModel)result.BusinessOperationData.Model;
        var receipt = Assert.Single(model.ReadReceipts);
        Assert.Equal("@DO", receipt.Role);
        Assert.Equal(5, receipt.Moment);
    }

    [Fact]
    public void ReadMessage_When_SameAddressee_Should_ReplaceReceipt()
    {
        var aggregate = MessageFixture.ExistingMessage();
        aggregate.ReadMessage(MessageFixture.Command("ReadMessage", 5), "@DO");

        var result = aggregate.ReadMessage(MessageFixture.Command("ReadMessage", 9), "@DO");

        var model = (IMessagesAnemicModel)result.BusinessOperationData.Model;
        Assert.Single(model.ReadReceipts);
        Assert.Equal(9, model.ReadReceipts[0].Moment);
    }

    [Fact]
    public void ReadMessage_When_EmptyAddressee_Should_Reject()
    {
        var result = MessageFixture.ExistingMessage()
            .ReadMessage(MessageFixture.Command("ReadMessage", 5), "  ");

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }
}
