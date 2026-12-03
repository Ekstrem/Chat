using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Chat.AccessControl.Domain.Tests;

public sealed class AccessCommandTests
{
    [Fact]
    public void GrantWriteAccess_WhenLmGrants_ShouldCreateStateAndDtfEvent()
    {
        var result = AgentAccessFixture.Empty().GrantWriteAccess(
            AgentAccessFixture.Command("GrantWriteAccess", "@LM@Chat", 1_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            AgentAccessFixture.WriteTarget);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var model = AgentAccessFixture.Model(result);
        Assert.Equal("Chat", model.Root.Product);
        Assert.Equal("@BE", model.Root.Role);
        var target = Assert.Single(model.WriteAccess.Targets);
        Assert.Equal(AgentAccessFixture.WriteTarget, target.Target);
        Assert.Equal(1_000, target.GrantedAt);
        Assert.Null(target.RevokedAt);
        Assert.Equal(new[] { "@EX", "@LM" }, model.Managers.Select(manager => manager.ManagerRole).ToArray());
        Assert.Equal("@LM@Chat", result.Event.Command.SubjectName);
        Assert.Contains("Root", result.Event.ChangedValueObjects.Keys);
        Assert.Contains("WriteAccess", result.Event.ChangedValueObjects.Keys);
    }

    [Fact]
    public void GrantWriteAccess_WhenActorIsNotManager_ShouldRejectAc1()
    {
        var result = AgentAccessFixture.Empty().GrantWriteAccess(
            AgentAccessFixture.Command("GrantWriteAccess", "@DO@Chat", 1_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            AgentAccessFixture.WriteTarget);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("AC1", StringComparison.Ordinal));
    }

    [Fact]
    public void GrantWriteAccess_WhenActiveTargetRepeated_ShouldNoOpWithoutDuplicateOrChangedVo()
    {
        var first = AgentAccessFixture.GrantedWrite();
        var result = AgentAccessFixture.Next(first).GrantWriteAccess(
            AgentAccessFixture.Command("GrantWriteAccess", "@EX@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            AgentAccessFixture.WriteTarget);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var target = Assert.Single(AgentAccessFixture.Model(result).WriteAccess.Targets);
        Assert.Equal(1_000, target.GrantedAt);
        Assert.Empty(result.ChangeValueObjects);
    }

    [Fact]
    public void RevokeWriteAccess_WhenTargetExists_ShouldRevokeImmediatelyWithCommandActor()
    {
        var first = AgentAccessFixture.GrantedWrite();
        var result = AgentAccessFixture.Next(first).RevokeWriteAccess(
            AgentAccessFixture.Command("RevokeWriteAccess", "@LM@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            AgentAccessFixture.WriteTarget);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var model = AgentAccessFixture.Model(result);
        Assert.Equal(2_000, Assert.Single(model.WriteAccess.Targets).RevokedAt);
        Assert.Empty(AgentAccessPolicy.ActiveWriteTargets(model));
        Assert.Equal("@LM@Chat", result.Event.Command.SubjectName);
        Assert.Contains("WriteAccess", result.Event.ChangedValueObjects.Keys);
    }

    [Fact]
    public void GrantReadAccess_WhenRevokedTargetGrantedAgain_ShouldReplaceWithoutDuplicate()
    {
        var granted = AgentAccessFixture.Empty().GrantReadAccess(
            AgentAccessFixture.Command("GrantReadAccess", "@EX@Chat", 1_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "XDiary");
        var revoked = AgentAccessFixture.Next(granted).RevokeReadAccess(
            AgentAccessFixture.Command("RevokeReadAccess", "@EX@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "XDiary");
        var result = AgentAccessFixture.Next(revoked).GrantReadAccess(
            AgentAccessFixture.Command("GrantReadAccess", "@LM@Chat", 3_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "XDiary");

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var target = Assert.Single(AgentAccessFixture.Model(result).ReadAccess.Targets);
        Assert.Equal(3_000, target.GrantedAt);
        Assert.Null(target.RevokedAt);
        Assert.Single(AgentAccessPolicy.ActiveReadTargets(AgentAccessFixture.Model(result)));
    }

    [Fact]
    public void RevokeReadAccess_WhenTargetMissing_ShouldSucceedAsNoOp()
    {
        var granted = AgentAccessFixture.Empty().GrantReadAccess(
            AgentAccessFixture.Command("GrantReadAccess", "@EX@Chat", 1_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "XDiary");
        var result = AgentAccessFixture.Next(granted).RevokeReadAccess(
            AgentAccessFixture.Command("RevokeReadAccess", "@EX@Chat", 2_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            "OtherProduct");

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        Assert.Single(AgentAccessFixture.Model(result).ReadAccess.Targets);
        Assert.Empty(result.ChangeValueObjects);
    }

    [Fact]
    public void GrantWriteAccess_WhenThrottleSetByNonLm_ShouldReject()
    {
        var throttle = Chat.AccessControl.Domain.Implementation.Throttle.CreateInstance(10, 2, 1_000, "@LM");
        var result = AgentAccessFixture.Empty().GrantWriteAccess(
            AgentAccessFixture.Command("GrantWriteAccess", "@EX@Chat", 1_000),
            AgentAccessFixture.Product,
            AgentAccessFixture.Role,
            AgentAccessFixture.WriteTarget,
            throttle);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("throttle", StringComparison.Ordinal));
    }

    [Fact]
    public void AgentAccessPolicy_WhenLmAddressesLm_ShouldAllowMetaChannelWithoutData()
    {
        Assert.True(AgentAccessPolicy.IsLmToLm("@LM@Chat", "@LM@XDiary"));
        Assert.False(AgentAccessPolicy.IsLmToLm("@LM@Chat", AgentAccessFixture.WriteTarget));
    }
}
