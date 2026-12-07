using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Abstraction;

/// <summary>Команды агрегата AgentAccess.</summary>
public interface IAgentAccessAggregate : IAggregate<IAccessControl>
{
    AggregateResult<IAccessControl, IAgentAccessAnemicModel> GrantWriteAccess(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target,
        long expiresAt,
        IThrottle? throttle = null);

    AggregateResult<IAccessControl, IAgentAccessAnemicModel> RevokeWriteAccess(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target);

    AggregateResult<IAccessControl, IAgentAccessAnemicModel> GrantReadAccess(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target,
        long expiresAt,
        IThrottle? throttle = null);

    AggregateResult<IAccessControl, IAgentAccessAnemicModel> RevokeReadAccess(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target);

    AggregateResult<IAccessControl, IAgentAccessAnemicModel> DelegateTopic(
        ICommandToAggregate command,
        string @delegate,
        TopicKind topicKind,
        string topicId,
        string topicProduct,
        long expiresAt);

    AggregateResult<IAccessControl, IAgentAccessAnemicModel> RevokeDelegation(
        ICommandToAggregate command,
        string @delegate,
        TopicKind topicKind,
        string topicId,
        string topicProduct);

    AggregateResult<IAccessControl, IAgentAccessAnemicModel> SetManagers(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        IEnumerable<string> managers);
}
