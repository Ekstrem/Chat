using Messages.Domain.Abstraction;
using Messages.Domain.Specifications;
using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Messages.Domain.Tests;

/// <summary>Тесты инвариантов/спецификаций — отдельно от агрегата (QG-702).</summary>
public sealed class ValidatorCoverageTests
{
    [Fact]
    public void AddresseeValidator_When_InvalidAddressee_ShouldReject()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "no-at-sign", "текст", null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("to", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExistingMessageValidator_When_NewAggregate_ShouldReject_AddAttachment()
    {
        var result = MessageFixture.EmptyAggregate()
            .AddAttachment(MessageFixture.Command("AddAttachment"), Guid.NewGuid());

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Fact]
    public void ExistingMessageValidator_When_NewAggregate_ShouldReject_ReadMessage()
    {
        var result = MessageFixture.EmptyAggregate()
            .ReadMessage(MessageFixture.Command("ReadMessage", 5), "@DO");

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Fact]
    public void FailedOperationResult_When_AnyInvariantFails_ShouldCarryReason()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "bad", "текст", null, null, null);

        Assert.Contains(result.Reason, reason => reason.Contains("to", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MessageTextValidator_When_EmptyText_ShouldReject()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", "   ", null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("text", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MessageTextValidator_When_BomPresent_ShouldReject()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", "\uFEFFтекст", null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Fact]
    public void NewMessageValidator_When_NewAggregate_ShouldAllow_SendMessage()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", "текст", null, null, null);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
    }

    [Fact]
    public void SecretFreeSpecification_When_GitHubToken_ShouldReject()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", "ghp_aaaaaaaaabbbbbbbbbbccccccccccddddeeeeffff", null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }
}