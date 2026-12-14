using Agents.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Agents.Domain.Tests;

public sealed class AgentLifecycleTests
{
    [Fact]
    public void RegisterSession_WhenFirstRegistration_ShouldCreateBoundAgent()
    {
        var result = AgentFixture.EmptyAggregate().RegisterSession(
            AgentFixture.Command("RegisterSession", version: 10),
            AgentFixture.Product,
            AgentFixture.Role,
            "session-1");

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var model = AgentFixture.Model(result);
        Assert.Equal(AgentFixture.Product, model.Root.Product);
        Assert.Equal(AgentFixture.Role, model.Root.Role);
        Assert.Equal(AgentState.Bound, model.State);
        Assert.NotNull(model.SessionBinding);
        Assert.Equal("session-1", model.SessionBinding.SessionId);
        Assert.Equal(10, model.SessionBinding.RegisteredAt);
        Assert.Equal(10, model.Version);
        Assert.Equal(
            new[] { "Root", "SessionBinding", "State" },
            result.BusinessOperationData.GetValueObjects().Keys.Order().ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RegisterSession_WhenSessionIdEmpty_ShouldReject(string sessionId)
    {
        var result = AgentFixture.EmptyAggregate().RegisterSession(
            AgentFixture.Command("RegisterSession"), AgentFixture.Product, AgentFixture.Role, sessionId);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("sessionId", StringComparison.Ordinal));
    }

    [Fact]
    public void RegisterSession_WhenSubjectDiffersFromRole_ShouldAllowOpenRegistration()
    {
        var result = AgentFixture.EmptyAggregate().RegisterSession(
            AgentFixture.Command("RegisterSession", subject: "@AR"),
            AgentFixture.Product,
            AgentFixture.Role,
            "session-1");

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        Assert.Equal(AgentFixture.Role, AgentFixture.Model(result).Root.Role);
    }

    [Theory]
    [InlineData("", AgentFixture.Role)]
    [InlineData(AgentFixture.Product, "")]
    public void RegisterSession_WhenIdentityPartEmpty_ShouldReject(string product, string role)
    {
        var subject = string.IsNullOrEmpty(role) ? AgentFixture.Role : role;
        var result = AgentFixture.EmptyAggregate().RegisterSession(
            AgentFixture.Command("RegisterSession", subject: subject), product, role, "session-1");

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Theory]
    [InlineData("@DO@DigiTFactory")]
    [InlineData("@X@Y")]
    [InlineData("DO")]
    [InlineData("@DO ")]
    public void RegisterSession_WhenRoleNotAtomic_ShouldReject(string role)
    {
        var result = AgentFixture.EmptyAggregate().RegisterSession(
            AgentFixture.Command("RegisterSession"), AgentFixture.Product, role, "session-1");

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("composite role not allowed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("@R2")]
    [InlineData("@DO_2")]
    public void RegisterSession_WhenRoleHasDigitsOrUnderscore_ShouldAllow(string role)
    {
        var result = AgentFixture.EmptyAggregate().RegisterSession(
            AgentFixture.Command("RegisterSession"), AgentFixture.Product, role, "session-1");

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
    }

    [Fact]
    public void RegisterSession_WhenNewSession_ShouldReplaceBindingWithoutChangingIdentity()
    {
        var previous = AgentFixture.RegisteredModel(version: 10);

        var result = AgentFixture.AggregateOf(previous).RegisterSession(
            AgentFixture.Command("RegisterSession", version: 11),
            AgentFixture.Product,
            AgentFixture.Role,
            "session-2");

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var model = AgentFixture.Model(result);
        Assert.Equal("session-2", model.SessionBinding!.SessionId);
        Assert.Equal(11, model.SessionBinding.RegisteredAt);
        Assert.Equal(previous.Root, model.Root);
        Assert.Equal("session-1", previous.SessionBinding!.SessionId);
        Assert.Equal(
            new[] { "SessionBinding" },
            result.BusinessOperationData.GetValueObjects().Keys.ToArray());
    }

    [Fact]
    public void RegisterSession_WhenSameBindingRepeated_ShouldReturnNoOpSuccess()
    {
        var previous = AgentFixture.RegisteredModel();

        var result = AgentFixture.AggregateOf(previous).RegisterSession(
            AgentFixture.Command("RegisterSession", version: 11),
            AgentFixture.Product,
            AgentFixture.Role,
            "session-1");

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        Assert.Equal(previous.Version, AgentFixture.Model(result).Version);
        Assert.Empty(result.BusinessOperationData.GetValueObjects());
    }

    [Fact]
    public void RegisterSession_WhenIdentityChanged_ShouldReject()
    {
        var previous = AgentFixture.RegisteredModel();

        var result = AgentFixture.AggregateOf(previous).RegisterSession(
            AgentFixture.Command("RegisterSession", version: 11),
            "OtherProduct",
            AgentFixture.Role,
            "session-2");

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("неизменна", StringComparison.Ordinal));
    }

    [Fact]
    public void DeregisterSession_WhenBound_ShouldBecomeUnboundAndClearBinding()
    {
        var previous = AgentFixture.RegisteredModel();

        var result = AgentFixture.AggregateOf(previous)
            .DeregisterSession(AgentFixture.Command("DeregisterSession", version: 11));

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var model = AgentFixture.Model(result);
        Assert.Equal(AgentState.Unbound, model.State);
        Assert.Null(model.SessionBinding);
        Assert.Equal(previous.Root, model.Root);
        Assert.Equal(
            new[] { "SessionBinding", "State" },
            result.BusinessOperationData.GetValueObjects().Keys.Order().ToArray());
    }

    [Fact]
    public void DeregisterSession_WhenAlreadyUnbound_ShouldReturnNoOpSuccess()
    {
        var bound = AgentFixture.RegisteredModel();
        var unboundResult = AgentFixture.AggregateOf(bound)
            .DeregisterSession(AgentFixture.Command("DeregisterSession", version: 11));
        var unbound = AgentFixture.Model(unboundResult);

        var result = AgentFixture.AggregateOf(unbound)
            .DeregisterSession(AgentFixture.Command("DeregisterSession", version: 12));

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        Assert.Equal(unbound.Version, AgentFixture.Model(result).Version);
        Assert.Empty(result.BusinessOperationData.GetValueObjects());
    }

    [Fact]
    public void DeregisterSession_WhenSubjectDiffersFromRole_ShouldAllowOpenDeregistration()
    {
        var previous = AgentFixture.RegisteredModel();

        var result = AgentFixture.AggregateOf(previous).DeregisterSession(
            AgentFixture.Command("DeregisterSession", subject: "@AR", version: 11));

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        Assert.Equal(AgentState.Unbound, AgentFixture.Model(result).State);
    }

    [Fact]
    public void DeregisterSession_WhenAgentDoesNotExist_ShouldReturnNoOpSuccess()
    {
        var result = AgentFixture.EmptyAggregate()
            .DeregisterSession(AgentFixture.Command("DeregisterSession"));

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Empty(result.BusinessOperationData.GetValueObjects());
    }

    [Fact]
    public void RemoveAgent_WhenBound_ShouldBecomeRemovedAndClearBinding()
    {
        var previous = AgentFixture.RegisteredModel();

        var result = AgentFixture.AggregateOf(previous)
            .RemoveAgent(AgentFixture.Command("RemoveAgent", subject: "@EX", version: 11));

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
        var model = AgentFixture.Model(result);
        Assert.Equal(AgentState.Removed, model.State);
        Assert.Null(model.SessionBinding);
        Assert.Equal(previous.Root, model.Root);
    }

    [Fact]
    public void AgentCommands_WhenRemoved_ShouldRejectEveryCommand()
    {
        var bound = AgentFixture.RegisteredModel();
        var removed = AgentFixture.Model(AgentFixture.AggregateOf(bound)
            .RemoveAgent(AgentFixture.Command("RemoveAgent", subject: "@EX", version: 11)));
        var aggregate = AgentFixture.AggregateOf(removed);

        var register = aggregate.RegisterSession(
            AgentFixture.Command("RegisterSession", version: 12),
            AgentFixture.Product,
            AgentFixture.Role,
            "session-2");
        var deregister = aggregate.DeregisterSession(AgentFixture.Command("DeregisterSession", version: 12));
        var remove = aggregate.RemoveAgent(AgentFixture.Command("RemoveAgent", subject: "@EX", version: 12));

        Assert.Equal(DomainOperationResultEnum.Exception, register.Result);
        Assert.Equal(DomainOperationResultEnum.Exception, deregister.Result);
        Assert.Equal(DomainOperationResultEnum.Exception, remove.Result);
    }
}
