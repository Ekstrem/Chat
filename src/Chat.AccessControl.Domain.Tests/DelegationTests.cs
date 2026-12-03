using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Chat.AccessControl.Domain.Tests;

public sealed class DelegationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1_000)]
    public void DelegateTopic_WhenExpiryMissingOrNotFuture_ShouldRejectAc3(long expiresAt)
    {
        var result = AgentAccessFixture.Delegated(expiresAt: expiresAt);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("AC3", StringComparison.Ordinal));
    }

    [Fact]
    public void DelegateTopic_WhenValid_ShouldStoreActorAsDelegatorAndRootAsDelegate()
    {
        var result = AgentAccessFixture.Delegated();

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var model = AgentAccessFixture.Model(result);
        var delegation = Assert.Single(model.Delegations);
        Assert.Equal(AgentAccessFixture.Delegator, delegation.Delegator);
        Assert.Equal(5_000, delegation.ExpiresAt);
        Assert.Equal("XDiary", model.Root.Product);
        Assert.Equal("@DO", model.Root.Role);
        Assert.Equal(AgentAccessFixture.Delegator, result.Event.Command.SubjectName);
        Assert.Contains("Delegations", result.Event.ChangedValueObjects.Keys);
    }

    [Fact]
    public void DelegateTopic_WhenDelegateEqualsDelegator_ShouldReject()
    {
        var result = AgentAccessFixture.Empty().DelegateTopic(
            AgentAccessFixture.Command("DelegateTopic", AgentAccessFixture.Delegator, 1_000),
            AgentAccessFixture.Delegator,
            TopicKind.Card,
            "BE-170",
            "Chat",
            5_000);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Fact]
    public void DelegateTopic_WhenActiveKeyRepeated_ShouldNoOpWithoutDuplicateOrChangedVo()
    {
        var first = AgentAccessFixture.Delegated();
        var result = AgentAccessFixture.Next(first).DelegateTopic(
            AgentAccessFixture.Command("DelegateTopic", AgentAccessFixture.Delegator, 2_000),
            AgentAccessFixture.Delegate,
            TopicKind.Card,
            "BE-170",
            "Chat",
            6_000);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var delegation = Assert.Single(AgentAccessFixture.Model(result).Delegations);
        Assert.Equal(5_000, delegation.ExpiresAt);
        Assert.Empty(result.ChangeValueObjects);
    }

    [Fact]
    public void RevokeDelegation_WhenDelegatorRevokes_ShouldSetRevokedAtAndRevokedBy()
    {
        var first = AgentAccessFixture.Delegated();
        var result = AgentAccessFixture.Next(first).RevokeDelegation(
            AgentAccessFixture.Command("RevokeDelegation", AgentAccessFixture.Delegator, 2_000),
            AgentAccessFixture.Delegate,
            TopicKind.Card,
            "BE-170",
            "Chat");

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var delegation = Assert.Single(AgentAccessFixture.Model(result).Delegations);
        Assert.Equal(2_000, delegation.RevokedAt);
        Assert.Equal(AgentAccessFixture.Delegator, delegation.RevokedBy);
        Assert.Empty(AgentAccessPolicy.ActiveDelegations(AgentAccessFixture.Model(result), 2_000));
    }

    [Fact]
    public void RevokeDelegation_WhenActorUnauthorized_ShouldRejectAc4()
    {
        var first = AgentAccessFixture.Delegated();
        var result = AgentAccessFixture.Next(first).RevokeDelegation(
            AgentAccessFixture.Command("RevokeDelegation", "@AR@Chat", 2_000),
            AgentAccessFixture.Delegate,
            TopicKind.Card,
            "BE-170",
            "Chat");

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("AC4", StringComparison.Ordinal));
        Assert.Null(Assert.Single(AgentAccessFixture.Model(first).Delegations).RevokedAt);
    }

    [Theory]
    [InlineData("@EX@Chat")]
    [InlineData("@LM@Chat")]
    public void RevokeDelegation_WhenOwnerOrLmRevokes_ShouldSucceed(string actor)
    {
        var first = AgentAccessFixture.Delegated();
        var result = AgentAccessFixture.Next(first).RevokeDelegation(
            AgentAccessFixture.Command("RevokeDelegation", actor, 2_000),
            AgentAccessFixture.Delegate,
            TopicKind.Card,
            "BE-170",
            "Chat");

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        Assert.Equal(actor, Assert.Single(AgentAccessFixture.Model(result).Delegations).RevokedBy);
    }

    [Fact]
    public void RevokeDelegation_WhenTopicKindsDiffer_ShouldRevokeOnlyRequestedKind()
    {
        var first = AgentAccessFixture.Delegated(topicKind: TopicKind.Question);
        var second = AgentAccessFixture.Next(first).DelegateTopic(
            AgentAccessFixture.Command("DelegateTopic", AgentAccessFixture.Delegator, 2_000),
            AgentAccessFixture.Delegate,
            TopicKind.Card,
            "BE-170",
            "Chat",
            6_000);
        var result = AgentAccessFixture.Next(second).RevokeDelegation(
            AgentAccessFixture.Command("RevokeDelegation", "@EX@Chat", 3_000),
            AgentAccessFixture.Delegate,
            TopicKind.Card,
            "BE-170",
            "Chat");

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var delegations = AgentAccessFixture.Model(result).Delegations;
        Assert.Equal(2, delegations.Count);
        Assert.Null(delegations.Single(delegation => delegation.TopicKind == TopicKind.Question).RevokedAt);
        Assert.Equal(3_000, delegations.Single(delegation => delegation.TopicKind == TopicKind.Card).RevokedAt);
    }

    [Fact]
    public void ActiveDelegations_WhenExpiryReached_ShouldExcludeWithoutMutation()
    {
        var model = AgentAccessFixture.Model(AgentAccessFixture.Delegated(expiresAt: 2_000));

        Assert.Single(AgentAccessPolicy.ActiveDelegations(model, 1_999));
        Assert.Empty(AgentAccessPolicy.ActiveDelegations(model, 2_000));
        Assert.Null(Assert.Single(model.Delegations).RevokedAt);
    }
}
