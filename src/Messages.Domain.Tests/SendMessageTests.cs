using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Messages.Domain.Tests;

/// <summary>Инварианты команды SendMessage (F-1, F-2, N-3).</summary>
public sealed class SendMessageTests
{
    [Fact]
    public void SendMessage_When_ValidInput_Should_CreateMessage()
    {
        var aggregate = MessageFixture.EmptyAggregate();

        var result = aggregate.SendMessage(
            MessageFixture.Command("SendMessage"),
            MessageFixture.Product,
            MessageFixture.Role,
            "@DO",
            "текст сообщения",
            null,
            null,
            null);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        Assert.NotEqual(Guid.Empty, result.Event.Id);
        Assert.Equal("SendMessage", result.Event.Command.CommandName);
    }

    [Fact]
    public void SendMessage_When_EmptyText_Should_Reject()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"),
            MessageFixture.Product,
            MessageFixture.Role,
            "@DO",
            "   ",
            null,
            null,
            null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("text", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("@DO")]
    [InlineData("@DO + @BE")]
    [InlineData("ALL")]
    public void SendMessage_When_ValidAddressees_Should_Accept(string to)
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"),
            MessageFixture.Product,
            MessageFixture.Role,
            to,
            "текст",
            null,
            null,
            null);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
    }

    [Theory]
    [InlineData("DO")]
    [InlineData("@")]
    [InlineData("")]
    public void SendMessage_When_InvalidAddressee_Should_Reject(string to)
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"),
            MessageFixture.Product,
            MessageFixture.Role,
            to,
            "текст",
            null,
            null,
            null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Fact]
    public void SendMessage_When_BomPresent_Should_Reject()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"),
            MessageFixture.Product,
            MessageFixture.Role,
            "@DO",
            "\uFEFFтекст",
            null,
            null,
            null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Fact]
    public void SendMessage_When_ReplacementCharacters_Should_Reject()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"),
            MessageFixture.Product,
            MessageFixture.Role,
            "@DO",
            "текст \uFFFD",
            null,
            null,
            null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Fact]
    public void SendMessage_When_CommandVersionSet_Should_UseAsTimestamp()
    {
        var version = 1_700_000_000_123L;

        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage", version),
            MessageFixture.Product,
            MessageFixture.Role,
            "@DO",
            "текст",
            null,
            null,
            null);

        var model = (IMessagesAnemicModel)result.BusinessOperationData.Model;
        Assert.Equal(version, model.Root.Timestamp);
        Assert.Equal(version, model.Version);
    }

    [Theory]
    [InlineData("текст\u0000")]
    [InlineData("текст\u0008")]
    [InlineData("текст\u001F")]
    public void SendMessage_When_ControlCharacters_Should_Reject(string text)
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", text, null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Fact]
    public void SendMessage_When_LoneSurrogate_Should_Reject()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", "текст \uD800", null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Theory]
    [InlineData("Привет, мир")]
    [InlineData("😀 emoji")]
    public void SendMessage_When_ValidUtf8_Should_Accept(string text)
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", text, null, null, null);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        Assert.Equal(text, ((IMessagesAnemicModel)result.BusinessOperationData.Model).Text.Value);
    }
}
