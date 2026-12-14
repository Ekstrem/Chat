using Messages.Domain.Abstraction;
using Messages.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Messages.Domain.Tests;

/// <summary>QG-705: новая версия строго больше предыдущей; откат виден как warning.</summary>
public sealed class MonotonicVersionTests
{
    [Fact]
    public void VersionRollbackWarning_When_AddAttachmentVersionEqualsPrevious_Should_RaiseAndWarn()
    {
        var first = MessageFixture.ExistingMessage().AddAttachment(
            MessageFixture.Command("AddAttachment", 2000), Guid.NewGuid());
        var model = (IMessagesAnemicModel)first.BusinessOperationData.Model;

        var result = Aggregate.CreateInstance(model).AddAttachment(
            MessageFixture.Command("AddAttachment", 2000), Guid.NewGuid());

        Assert.Equal(DomainOperationResultEnum.WithWarnings, result.Result);
        var adjusted = (IMessagesAnemicModel)result.BusinessOperationData.Model;
        Assert.Equal(2001, adjusted.Version);
        Assert.Contains(result.Reason, reason => reason.Contains("previous+1", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadMessage_When_VersionGoesBackwards_Should_RaiseAndWarn()
    {
        var first = MessageFixture.ExistingMessage().AddAttachment(
            MessageFixture.Command("AddAttachment", 2000), Guid.NewGuid());
        var model = (IMessagesAnemicModel)first.BusinessOperationData.Model;

        var result = Aggregate.CreateInstance(model).ReadMessage(
            MessageFixture.Command("ReadMessage", 1999), "@DO");

        Assert.Equal(DomainOperationResultEnum.WithWarnings, result.Result);
        var adjusted = (IMessagesAnemicModel)result.BusinessOperationData.Model;
        Assert.Equal(2001, adjusted.Version);
        Assert.Equal(2001, Assert.Single(adjusted.ReadReceipts).Moment);
    }

    [Fact]
    public void AddAttachment_When_VersionAdvances_Should_SucceedWithoutWarnings()
    {
        var result = MessageFixture.ExistingMessage().AddAttachment(
            MessageFixture.Command("AddAttachment", 2000), Guid.NewGuid());

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        Assert.Empty(result.Reason);
    }
}
