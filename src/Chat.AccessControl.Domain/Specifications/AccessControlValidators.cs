using Chat.AccessControl.Domain.Abstraction;
using Chat.AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Specifications;

internal sealed class AgentAccessRootValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(AgentAccessRootValidator);
    public string Reason => "product/role: идентичность агента обязательна и неизменяема";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        => (IsValid(obj.Model.Root)
            && (AgentAccessIdentity.IsNew(obj.Aggregate) || SameRoot(obj.Aggregate.Root, obj.Model.Root)))
           || IsEmptyRevokeNoOp(obj);

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model && IsValid(model.Root);

    internal static bool IsValid(IAgentAccessRoot root)
        => AgentAccessIdentity.IsProduct(root.Product) && AgentAccessIdentity.IsRole(root.Role);

    private static bool SameRoot(IAgentAccessRoot left, IAgentAccessRoot right)
        => string.Equals(left.Product, right.Product, StringComparison.OrdinalIgnoreCase)
           && string.Equals(left.Role, right.Role, StringComparison.OrdinalIgnoreCase);

    private static bool IsEmptyRevokeNoOp(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        => AgentAccessIdentity.IsNew(obj.Aggregate)
           && AgentAccessIdentity.IsNew(obj.Model)
           && (obj.Model.CommandName == "RevokeWriteAccess" || obj.Model.CommandName == "RevokeReadAccess")
           && obj.Model.WriteAccess.Targets.Count == 0
           && obj.Model.ReadAccess.Targets.Count == 0
           && obj.Model.Delegations.Count == 0
           && obj.Model.Managers.Count == 0;
}

/// <summary>AC1: правами управляет только AccessManager; владелец и LM действуют по умолчанию.</summary>
internal sealed class AccessManagerAuthorizationValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(AccessManagerAuthorizationValidator);
    public string Reason => "AC1: инициатор не является AccessManager агента";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        // Root кандидата несёт product субъекта даже на новом агрегате (RootFor).
        => AgentAccessIdentity.IsAccessManager(obj.Model, obj.Model.SubjectName);

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model
           && AgentAccessIdentity.IsAccessManager(model, model.SubjectName);
}

internal sealed class OwnerAuthorizationValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(OwnerAuthorizationValidator);
    public string Reason => "SetManagers: полную замену списка выполняет только владелец";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        => AgentAccessIdentity.IsOwner(obj.Model.SubjectName);

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model && AgentAccessIdentity.IsOwner(model.SubjectName);
}

/// <summary>
/// AC3: у каждого права, ВЫДАННОГО командой, обязателен конечный срок позже выдачи.
/// Legacy-записи без срока (expiresAt == 0), унаследованные от агрегата до контракта,
/// новую команду не блокируют: по AC6 они не активны и заменяются при перевыдаче.
/// Новая запись без срока остаётся запрещённой — сравнение идёт с состоянием агрегата.
/// </summary>
internal sealed class AccessGrantExpiryValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(AccessGrantExpiryValidator);
    public string Reason => "AC3: expiresAt обязателен и должен быть больше grantedAt";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        => ValidTargets(obj.Model.WriteAccess.Targets, obj.Aggregate.WriteAccess.Targets)
           && ValidTargets(obj.Model.ReadAccess.Targets, obj.Aggregate.ReadAccess.Targets);

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model
           && ValidTargets(model.WriteAccess.Targets, Array.Empty<IAccessTarget>())
           && ValidTargets(model.ReadAccess.Targets, Array.Empty<IAccessTarget>());

    private static bool ValidTargets(IReadOnlyList<IAccessTarget> targets, IReadOnlyList<IAccessTarget> inherited)
        => targets.All(target => target.ExpiresAt > target.GrantedAt
                                 || (target.ExpiresAt == 0 && IsLegacy(target, inherited)));

    private static bool IsLegacy(IAccessTarget target, IReadOnlyList<IAccessTarget> inherited)
        => inherited.Any(existing => ReferenceEquals(existing, target));
}

/// <summary>
/// AC5: цели уникальны по строке target внутри коллекции; VO и throttle валидны.
/// Legacy-запись без срока (унаследована от агрегата до контракта) форму цели не ломает:
/// она не активна по AC6 и заменяется при перевыдаче. Новая невалидная запись запрещена.
/// </summary>
internal sealed class AccessTargetsValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(AccessTargetsValidator);
    public string Reason => "target: невалидная цель, throttle или дубль активной/исторической цели";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        => ValidTargets(obj.Model.WriteAccess.Targets, obj.Aggregate.WriteAccess.Targets)
           && ValidTargets(obj.Model.ReadAccess.Targets, obj.Aggregate.ReadAccess.Targets);

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model
           && ValidTargets(model.WriteAccess.Targets, Array.Empty<IAccessTarget>())
           && ValidTargets(model.ReadAccess.Targets, Array.Empty<IAccessTarget>());

    private static bool ValidTargets(IReadOnlyList<IAccessTarget> targets, IReadOnlyList<IAccessTarget> inherited)
        => targets.All(target => AccessTarget.IsValid(target) || IsLegacyWithoutExpiry(target, inherited))
           && targets.GroupBy(target => target.Target, StringComparer.OrdinalIgnoreCase).All(group => group.Count() == 1);

    private static bool IsLegacyWithoutExpiry(IAccessTarget target, IReadOnlyList<IAccessTarget> inherited)
        => target.ExpiresAt == 0 && inherited.Any(existing => ReferenceEquals(existing, target));
}

internal sealed class ThrottleGrantValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(ThrottleGrantValidator);
    public string Reason => "throttle: эксплуатационные лимиты при grant задаёт только LM";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
    {
        var changed = obj.Model.WriteAccess.Targets.Concat(obj.Model.ReadAccess.Targets)
            .Where(target => target.Throttle is not null)
            .Where(target => !ContainsReference(obj.Aggregate.WriteAccess.Targets, target)
                             && !ContainsReference(obj.Aggregate.ReadAccess.Targets, target));
        return AgentAccessIdentity.IsLm(obj.Model.SubjectName) || !changed.Any();
    }

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model
           && (AgentAccessIdentity.IsLm(model.SubjectName)
               || model.WriteAccess.Targets.Concat(model.ReadAccess.Targets).All(target => target.Throttle is null));

    private static bool ContainsReference(IEnumerable<IAccessTarget> targets, IAccessTarget expected)
        => targets.Any(target => ReferenceEquals(target, expected));
}

internal sealed class AccessManagersValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(AccessManagersValidator);
    public string Reason => "managers: managerRole/since невалидны или список содержит дубли";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        => Valid(obj.Model.Managers);

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model && Valid(model.Managers);

    private static bool Valid(IReadOnlyList<IAccessManager> managers)
        => managers.All(manager => AgentAccessIdentity.IsManagerRole(manager.ManagerRole) && manager.Since > 0)
           && managers.GroupBy(manager => manager.ManagerRole, StringComparer.OrdinalIgnoreCase).All(group => group.Count() == 1);
}

/// <summary>Общая форма VO и уникальность (delegator, topicKind, topicId, topicProduct).</summary>
internal sealed class DelegationsValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(DelegationsValidator);
    public string Reason => "delegation: невалидная тема, revokedBy или дубль делегации";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        => Valid(obj.Model.Delegations);

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model && Valid(model.Delegations);

    private static bool Valid(IReadOnlyList<ITopicDelegation> delegations)
    {
        if (delegations.Any(delegation => !Valid(delegation)))
        {
            return false;
        }

        for (var left = 0; left < delegations.Count; left++)
        {
            for (var right = left + 1; right < delegations.Count; right++)
            {
                if (TopicDelegation.SameKey(delegations[left], delegations[right]))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool Valid(ITopicDelegation delegation)
        => AgentAccessIdentity.IsAgentTarget(delegation.Delegator)
           && Enum.IsDefined(typeof(TopicKind), delegation.TopicKind)
           && !string.IsNullOrWhiteSpace(delegation.TopicId)
           && AgentAccessIdentity.IsProduct(delegation.TopicProduct)
           && delegation.ExpiresAt > 0
           && (delegation.RevokedAt.HasValue
               ? delegation.RevokedAt > 0 && !string.IsNullOrWhiteSpace(delegation.RevokedBy)
               : string.IsNullOrEmpty(delegation.RevokedBy));
}

/// <summary>AC3 и источник delegator; AC2 проверяется Application над правами делегатора.</summary>
internal sealed class DelegateTopicValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(DelegateTopicValidator);
    public string Reason => "AC3: expiresAt обязателен и должен быть в будущем; delegator должен совпадать с SubjectName";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
    {
        var added = obj.Model.Delegations
            .Where(candidate => obj.Aggregate.Delegations.All(original => !ReferenceEquals(original, candidate)));
        return AgentAccessIdentity.IsAgentTarget(obj.Model.SubjectName)
               && !AgentAccessIdentity.SameAgent(obj.Model.SubjectName, AgentAccessIdentity.Format(obj.Model.Root))
               && added.All(candidate =>
                   AgentAccessIdentity.SameAgent(candidate.Delegator, obj.Model.SubjectName)
                   && candidate.ExpiresAt > obj.Model.Version
                   && candidate.RevokedAt is null
                   && candidate.RevokedBy is null);
    }

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model
           && model.Delegations.Where(delegation => delegation.RevokedAt is null)
               .All(delegation => delegation.ExpiresAt > model.Version);
}

/// <summary>AC4: отзывает делегатор, владелец или LM; revokedBy берётся только из SubjectName.</summary>
internal sealed class DelegationRevokerValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(DelegationRevokerValidator);
    public string Reason => "AC4: отозвать делегацию могут только делегатор, владелец или LM";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
    {
        var revoked = obj.Model.Delegations
            .Where(candidate => candidate.RevokedAt.HasValue)
            .Where(candidate => obj.Aggregate.Delegations.All(original => !ReferenceEquals(original, candidate)));
        return revoked.All(candidate =>
        {
            var original = obj.Aggregate.Delegations.FirstOrDefault(
                delegation => TopicDelegation.SameKey(delegation, candidate));
            return original is not null
                   && original.RevokedAt is null
                   && candidate.RevokedAt == obj.Model.Version
                   && string.Equals(candidate.RevokedBy, obj.Model.SubjectName, StringComparison.Ordinal)
                   && (AgentAccessIdentity.SameAgent(original.Delegator, obj.Model.SubjectName)
                       || AgentAccessIdentity.IsOwner(obj.Model.SubjectName)
                       || AgentAccessIdentity.IsLm(obj.Model.SubjectName));
        });
    }

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model
           && model.Delegations.Where(delegation => delegation.RevokedAt.HasValue)
               .All(delegation => !string.IsNullOrWhiteSpace(delegation.RevokedBy));
}
