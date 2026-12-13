using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Messages.Domain.Tests;

/// <summary>Регрессии обязательной доменной идентичности сообщения.</summary>
public sealed class MessageRootValidatorTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    public void MessageRootValidator_When_ProductMissing_ShouldRejectSendMessage(string? product)
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), product!, MessageFixture.Role,
            "@DO", "текст", null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("product", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    public void MessageRootValidator_When_RoleMissing_ShouldRejectSendMessage(string? role)
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, role!,
            "@DO", "текст", null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("role", StringComparison.OrdinalIgnoreCase));
    }
}
