using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Messages.Domain.Tests;

/// <summary>Addressee=(product,role): явная маршрутизация и валидация.</summary>
public sealed class AddresseeContractTests
{
    [Fact]
    public void Addressee_When_ShortForm_Should_UseSenderProduct()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), "XDiary", MessageFixture.Role,
            "@DO", "текст", null, null, null);

        var item = Assert.Single(result.BusinessOperationData.Model.Addressee.Items);
        Assert.Equal("XDiary", item.Product);
        Assert.Equal("@DO", item.Role);
    }

    [Fact]
    public void Addressee_When_FullForm_Should_UseTargetProduct()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), "XDiary", MessageFixture.Role,
            "@LM@Chat", "текст", null, null, null);

        var item = Assert.Single(result.BusinessOperationData.Model.Addressee.Items);
        Assert.Equal("Chat", item.Product);
        Assert.Equal("@LM", item.Role);
        Assert.Equal("XDiary", result.BusinessOperationData.Model.Root.Product);
    }

    [Fact]
    public void Addressee_When_Duplicates_Should_CollapseAndPreserveOrder()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO@Chat + @DO@Chat + @TE@XDiary", "текст", null, null, null);

        Assert.Equal(2, result.BusinessOperationData.Model.Addressee.Items.Count);
        Assert.Equal("@DO", result.BusinessOperationData.Model.Addressee.Items[0].Role);
        Assert.Equal("@TE", result.BusinessOperationData.Model.Addressee.Items[1].Role);
    }

    [Fact]
    public void Addressee_When_AllForProduct_Should_BeValid()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "ALL@XDiary", "текст", null, null, null);

        var item = Assert.Single(result.BusinessOperationData.Model.Addressee.Items);
        Assert.Equal("XDiary", item.Product);
        Assert.Equal("ALL", item.Role);
    }

    [Fact]
    public void Addressee_When_AllAndConcreteSameProduct_Should_Reject()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "ALL + @DO", "текст", null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Theory]
    [InlineData("@DO@@Chat")]
    [InlineData("ALL@@Chat")]
    [InlineData("@DO@")]
    [InlineData("ALL@")]
    public void Addressee_When_TokenInvalid_Should_Reject(string to)
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            to, "текст", null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }
}
