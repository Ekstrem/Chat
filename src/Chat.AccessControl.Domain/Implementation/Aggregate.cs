using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Specifications;
using DigiTFactory.Libraries.SeedWorks.Characteristics;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Implementation;

/// <summary>Агрегат AgentAccess: права, делегации тем и управляющие одного агента.</summary>
internal sealed class Aggregate : IAgentAccessAggregate
{
    private readonly IAgentAccessAnemicModel _model;

    private Aggregate(IAgentAccessAnemicModel model) => _model = model;

    public static Aggregate CreateInstance(IAgentAccessAnemicModel model) => new(model);

    public Guid Id => _model.Id;
    public long Version => _model.Version;
    public string CommandName => _model.CommandName;
    public string SubjectName => _model.SubjectName;
    public Guid CorrelationToken => _model.CorrelationToken;
    public IDictionary<string, IValueObject> Invariants => _model.Invariants;
    public IDictionary<string, IValueObject> GetValueObjects() => _model.GetValueObjects();

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> GrantWriteAccess(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target,
        long expiresAt,
        IThrottle? throttle = null)
    {
        var candidate = GrantCandidate(command, subjectProduct, subjectRole, target, expiresAt, throttle, true);
        return AggregateOperation<IAccessControl>.Commit(_model, candidate)
            .ValidateCommand<AgentAccessRootValidator>()
            .ValidateCommand<AccessManagerAuthorizationValidator>()
            .ValidateCommand<AccessGrantExpiryValidator>()
            .ValidateCommand<AccessTargetsValidator>()
            .ValidateCommand<ThrottleGrantValidator>()
            .ValidateCommand<AccessManagersValidator>()
            .WithoutStateAssertions();
    }

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> RevokeWriteAccess(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target)
    {
        var candidate = RevokeCandidate(command, subjectProduct, subjectRole, target, true);
        return AggregateOperation<IAccessControl>.Commit(_model, candidate)
            .ValidateCommand<AgentAccessRootValidator>()
            .ValidateCommand<AccessManagerAuthorizationValidator>()
            .ValidateCommand<AccessTargetsValidator>()
            .ValidateCommand<AccessManagersValidator>()
            .WithoutStateAssertions();
    }

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> GrantReadAccess(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target,
        long expiresAt,
        IThrottle? throttle = null)
    {
        var candidate = GrantCandidate(command, subjectProduct, subjectRole, target, expiresAt, throttle, false);
        return AggregateOperation<IAccessControl>.Commit(_model, candidate)
            .ValidateCommand<AgentAccessRootValidator>()
            .ValidateCommand<AccessManagerAuthorizationValidator>()
            .ValidateCommand<AccessGrantExpiryValidator>()
            .ValidateCommand<AccessTargetsValidator>()
            .ValidateCommand<ThrottleGrantValidator>()
            .ValidateCommand<AccessManagersValidator>()
            .WithoutStateAssertions();
    }

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> RevokeReadAccess(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target)
    {
        var candidate = RevokeCandidate(command, subjectProduct, subjectRole, target, false);
        return AggregateOperation<IAccessControl>.Commit(_model, candidate)
            .ValidateCommand<AgentAccessRootValidator>()
            .ValidateCommand<AccessManagerAuthorizationValidator>()
            .ValidateCommand<AccessTargetsValidator>()
            .ValidateCommand<AccessManagersValidator>()
            .WithoutStateAssertions();
    }

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> DelegateTopic(
        ICommandToAggregate command,
        string @delegate,
        TopicKind topicKind,
        string topicId,
        string topicProduct,
        long expiresAt)
    {
        var candidate = DelegateCandidate(command, @delegate, topicKind, topicId, topicProduct, expiresAt);
        return AggregateOperation<IAccessControl>.Commit(_model, candidate)
            .ValidateCommand<AgentAccessRootValidator>()
            .ValidateCommand<DelegateTopicValidator>()
            .ValidateCommand<DelegationsValidator>()
            .ValidateCommand<AccessManagersValidator>()
            .WithoutStateAssertions();
    }

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> RevokeDelegation(
        ICommandToAggregate command,
        string @delegate,
        TopicKind topicKind,
        string topicId,
        string topicProduct)
    {
        var candidate = RevokeDelegationCandidate(command, @delegate, topicKind, topicId, topicProduct);
        return AggregateOperation<IAccessControl>.Commit(_model, candidate)
            .ValidateCommand<AgentAccessRootValidator>()
            .ValidateCommand<DelegationRevokerValidator>()
            .ValidateCommand<SingleDelegationRevocationValidator>()
            .ValidateCommand<DelegationsValidator>()
            .ValidateCommand<AccessManagersValidator>()
            .WithoutStateAssertions();
    }

    public AggregateResult<IAccessControl, IAgentAccessAnemicModel> SetManagers(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        IEnumerable<string> managers)
    {
        var candidate = ManagersCandidate(command, subjectProduct, subjectRole, managers);
        return AggregateOperation<IAccessControl>.Commit(_model, candidate)
            .ValidateCommand<AgentAccessRootValidator>()
            .ValidateCommand<OwnerAuthorizationValidator>()
            .ValidateCommand<AccessManagersValidator>()
            .WithoutStateAssertions();
    }

    private IAgentAccessAnemicModel GrantCandidate(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target,
        long expiresAt,
        IThrottle? throttle,
        bool write)
    {
        var version = ResolveVersion(command);
        AccessTarget.TryCreate(target, version, expiresAt, throttle, out var accessTarget, out _);
        var source = write ? _model.WriteAccess.Targets : _model.ReadAccess.Targets;
        var active = source.FirstOrDefault(existing =>
            existing.RevokedAt is null
            && existing.ExpiresAt > version
            && string.Equals(existing.Target, target, StringComparison.OrdinalIgnoreCase));
        var changed = active is null || !AccessTarget.IsValid(accessTarget);
        var targets = changed
            ? source.Where(existing => !string.Equals(existing.Target, target, StringComparison.OrdinalIgnoreCase))
                .Append(accessTarget)
                .ToArray()
            : source;
        var writeAccess = !changed && write
            ? _model.WriteAccess
            : write
                ? WriteAccess.CreateInstance(targets)
                : _model.WriteAccess;
        var readAccess = !changed && !write
            ? _model.ReadAccess
            : !write
                ? ReadAccess.CreateInstance(targets)
                : _model.ReadAccess;
        return CreateCandidate(
            command,
            version,
            RootFor(subjectProduct, subjectRole),
            writeAccess,
            readAccess,
            _model.Delegations,
            ManagersForCreation(version));
    }

    private IAgentAccessAnemicModel RevokeCandidate(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        string target,
        bool write)
    {
        var version = ResolveVersion(command);
        var validTarget = AccessTarget.IsValidTarget(target);
        var validRoot = AgentAccessIdentity.IsProduct(subjectProduct) && AgentAccessIdentity.IsRole(subjectRole);
        if (AgentAccessIdentity.IsNew(_model) && validTarget && validRoot)
        {
            return CopyEmptyForNoOp(command, version);
        }

        var source = write ? _model.WriteAccess.Targets : _model.ReadAccess.Targets;
        var active = validTarget
            ? source.FirstOrDefault(existing =>
                existing.RevokedAt is null
                && string.Equals(existing.Target, target, StringComparison.OrdinalIgnoreCase))
            : null;
        var targets = source;
        if (active is not null)
        {
            var revoked = AccessTarget.CreateInstance(
                active.Target,
                active.GrantedAt,
                active.ExpiresAt,
                version,
                active.Throttle);
            targets = source.Select(existing => ReferenceEquals(existing, active) ? revoked : existing).ToArray();
        }
        else if (AgentAccessIdentity.IsNew(_model) && !validTarget)
        {
            targets = new[] { AccessTarget.CreateInstance(target ?? string.Empty, version, 0, null, null) };
        }

        var writeAccess = write && (active is not null || targets != source)
            ? WriteAccess.CreateInstance(targets)
            : _model.WriteAccess;
        var readAccess = !write && (active is not null || targets != source)
            ? ReadAccess.CreateInstance(targets)
            : _model.ReadAccess;
        return CreateCandidate(
            command,
            version,
            RootFor(subjectProduct, subjectRole),
            writeAccess,
            readAccess,
            _model.Delegations,
            _model.Managers);
    }

    private IAgentAccessAnemicModel DelegateCandidate(
        ICommandToAggregate command,
        string @delegate,
        TopicKind topicKind,
        string topicId,
        string topicProduct,
        long expiresAt)
    {
        var version = ResolveVersion(command);
        var parsed = AgentAccessIdentity.TryParseAgentTarget(@delegate, out var product, out var role);
        var root = parsed
            ? RootFor(product, role)
            : AgentAccessRoot.CreateInstance(@delegate ?? string.Empty, string.Empty);
        var delegation = TopicDelegation.CreateInstance(
            command.SubjectName,
            topicKind,
            topicId,
            topicProduct,
            expiresAt);
        var validInput = parsed
                         && Enum.IsDefined(typeof(TopicKind), topicKind)
                         && !string.IsNullOrWhiteSpace(topicId)
                         && AgentAccessIdentity.IsProduct(topicProduct)
                         && expiresAt > version;
        var duplicate = validInput
            ? _model.Delegations.FirstOrDefault(existing =>
                TopicDelegation.SameKey(existing, delegation)
                && existing.RevokedAt is null
                && existing.ExpiresAt > version)
            : null;
        var delegations = duplicate is null
            ? _model.Delegations.Where(existing => !TopicDelegation.SameKey(existing, delegation))
                .Append(delegation)
                .ToArray()
            : _model.Delegations;
        return CreateCandidate(
            command,
            version,
            root,
            _model.WriteAccess,
            _model.ReadAccess,
            delegations,
            ManagersForCreation(version));
    }

    private IAgentAccessAnemicModel RevokeDelegationCandidate(
        ICommandToAggregate command,
        string @delegate,
        TopicKind topicKind,
        string topicId,
        string topicProduct)
    {
        var version = ResolveVersion(command);
        var parsed = AgentAccessIdentity.TryParseAgentTarget(@delegate, out var product, out var role);
        var root = parsed
            ? RootFor(product, role)
            : AgentAccessRoot.CreateInstance(@delegate ?? string.Empty, string.Empty);
        var matches = FindDelegations(topicKind, topicId, topicProduct);
        var permitted = matches.Where(delegation => CanRevoke(delegation, command.SubjectName)).ToArray();
        var selected = permitted.Length == 1
            ? permitted[0]
            : permitted.Length == 0 && matches.Count == 1
                ? matches[0]
                : null;
        var delegations = _model.Delegations;
        if (selected is not null)
        {
            var revoked = TopicDelegation.CreateInstance(
                selected.Delegator,
                selected.TopicKind,
                selected.TopicId,
                selected.TopicProduct,
                selected.ExpiresAt,
                version,
                command.SubjectName);
            delegations = _model.Delegations
                .Select(existing => ReferenceEquals(existing, selected) ? revoked : existing)
                .ToArray();
        }

        return CreateCandidate(
            command,
            version,
            root,
            _model.WriteAccess,
            _model.ReadAccess,
            delegations,
            _model.Managers);
    }

    private IAgentAccessAnemicModel ManagersCandidate(
        ICommandToAggregate command,
        string subjectProduct,
        string subjectRole,
        IEnumerable<string> managers)
    {
        var version = ResolveVersion(command);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var replacements = new List<IAccessManager>();
        IEnumerable<string?> requestedManagers;
        if (managers is null)
        {
            requestedManagers = new string?[] { null };
        }
        else
        {
            requestedManagers = managers;
        }

        foreach (var managerRole in requestedManagers)
        {
            if (managerRole is not null && !seen.Add(managerRole))
            {
                continue;
            }

            var since = managerRole is null
                ? version
                : _model.Managers.FirstOrDefault(manager => string.Equals(
                    manager.ManagerRole,
                    managerRole,
                    StringComparison.OrdinalIgnoreCase))?.Since ?? version;
            replacements.Add(AccessManager.CreateInstance(managerRole ?? string.Empty, since));
        }

        return CreateCandidate(
            command,
            version,
            RootFor(subjectProduct, subjectRole),
            _model.WriteAccess,
            _model.ReadAccess,
            _model.Delegations,
            replacements);
    }

    private IReadOnlyList<ITopicDelegation> FindDelegations(
        TopicKind topicKind,
        string topicId,
        string topicProduct)
        => _model.Delegations
            .Where(delegation => delegation.RevokedAt is null
                                 && delegation.TopicKind == topicKind
                                 && string.Equals(delegation.TopicId, topicId, StringComparison.Ordinal)
                                 && string.Equals(delegation.TopicProduct, topicProduct, StringComparison.OrdinalIgnoreCase))
            .ToArray();

    private static bool CanRevoke(ITopicDelegation delegation, string actor)
        => AgentAccessIdentity.SameAgent(delegation.Delegator, actor)
           || AgentAccessIdentity.IsOwner(actor)
           || AgentAccessIdentity.IsLm(actor);

    private IAgentAccessRoot RootFor(string product, string role)
    {
        var requested = AgentAccessRoot.CreateInstance(product, role);
        if (AgentAccessIdentity.IsNew(_model))
        {
            return requested;
        }

        return string.Equals(_model.Root.Product, product, StringComparison.OrdinalIgnoreCase)
               && string.Equals(_model.Root.Role, role, StringComparison.OrdinalIgnoreCase)
            ? _model.Root
            : requested;
    }

    private IReadOnlyList<IAccessManager> ManagersForCreation(long version)
        => AgentAccessIdentity.IsNew(_model)
            ? new[]
            {
                AccessManager.CreateInstance(AgentAccessIdentity.OwnerRole, version),
                AccessManager.CreateInstance(AgentAccessIdentity.LmRole, version)
            }
            : _model.Managers;

    private AnemicModel CreateCandidate(
        ICommandToAggregate command,
        long version,
        IAgentAccessRoot root,
        IWriteAccess writeAccess,
        IReadAccess readAccess,
        IReadOnlyList<ITopicDelegation> delegations,
        IReadOnlyList<IAccessManager> managers)
        => new()
        {
            Id = _model.Id == Guid.Empty ? Guid.NewGuid() : _model.Id,
            Version = version,
            CommandName = command.CommandName,
            SubjectName = command.SubjectName,
            CorrelationToken = command.CorrelationToken,
            Root = root,
            WriteAccess = writeAccess,
            ReadAccess = readAccess,
            Delegations = delegations,
            Managers = managers
        };

    private DefaultAnemicModel CopyEmptyForNoOp(ICommandToAggregate command, long version)
        => new()
        {
            Id = _model.Id,
            Version = version,
            CommandName = command.CommandName,
            SubjectName = command.SubjectName,
            CorrelationToken = command.CorrelationToken,
            Root = _model.Root,
            WriteAccess = _model.WriteAccess,
            ReadAccess = _model.ReadAccess,
            Delegations = _model.Delegations,
            Managers = _model.Managers
        };

    private long ResolveVersion(ICommandToAggregate command)
    {
        var requested = command.Version > 0
            ? command.Version
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_model.Version == 0 || requested > _model.Version)
        {
            return requested;
        }

        if (_model.Version == long.MaxValue)
        {
            throw new InvalidOperationException("version: достигнут максимум DTF Version, previous+1 невозможен");
        }

        return _model.Version + 1;
    }
}
