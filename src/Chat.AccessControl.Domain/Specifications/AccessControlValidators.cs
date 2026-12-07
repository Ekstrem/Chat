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
    public string Reason => "product/role: РёРґРµРЅС‚РёС‡РЅРѕСЃС‚СЊ Р°РіРµРЅС‚Р° РѕР±СЏР·Р°С‚РµР»СЊРЅР° Рё РЅРµРёР·РјРµРЅСЏРµРјР°";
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

/// <summary>AC1: РїСЂР°РІР°РјРё СѓРїСЂР°РІР»СЏРµС‚ С‚РѕР»СЊРєРѕ AccessManager; РІР»Р°РґРµР»РµС† Рё LM РґРµР№СЃС‚РІСѓСЋС‚ РїРѕ СѓРјРѕР»С‡Р°РЅРёСЋ.</summary>
internal sealed class AccessManagerAuthorizationValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(AccessManagerAuthorizationValidator);
    public string Reason => "AC1: РёРЅРёС†РёР°С‚РѕСЂ РЅРµ СЏРІР»СЏРµС‚СЃСЏ AccessManager Р°РіРµРЅС‚Р°";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        // Root РєР°РЅРґРёРґР°С‚Р° РЅРµСЃС‘С‚ product СЃСѓР±СЉРµРєС‚Р° РґР°Р¶Рµ РЅР° РЅРѕРІРѕРј Р°РіСЂРµРіР°С‚Рµ (RootFor).
        => AgentAccessIdentity.IsAccessManager(obj.Model, obj.Model.SubjectName);

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model
           && AgentAccessIdentity.IsAccessManager(model, model.SubjectName);
}

internal sealed class OwnerAuthorizationValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(OwnerAuthorizationValidator);
    public string Reason => "SetManagers: РїРѕР»РЅСѓСЋ Р·Р°РјРµРЅСѓ СЃРїРёСЃРєР° РІС‹РїРѕР»РЅСЏРµС‚ С‚РѕР»СЊРєРѕ РІР»Р°РґРµР»РµС†";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        => AgentAccessIdentity.IsOwner(obj.Model.SubjectName);

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model && AgentAccessIdentity.IsOwner(model.SubjectName);
}

/// <summary>РљСЂРёС‚РµСЂРёР№ legacy-Р·Р°РїРёСЃРё: СЃСЂР°РІРЅРµРЅРёРµ РџРћ Р—РќРђР§Р•РќРР®, РЅРµ РїРѕ СЃСЃС‹Р»РєРµ.</summary>
internal static class LegacyTarget
{
    /// <summary>
    /// Р—Р°РїРёСЃСЊ Р±РµР· СЃСЂРѕРєР°, РєРѕС‚РѕСЂР°СЏ СѓР¶Рµ Р±С‹Р»Р° РІ Р°РіСЂРµРіР°С‚Рµ РґРѕ РєРѕРјР°РЅРґС‹ (С‚РѕС‚ Р¶Рµ target Рё grantedAt).
    /// РџРѕ Р·РЅР°С‡РµРЅРёСЋ, Р° РЅРµ РїРѕ ReferenceEquals: GrantCandidate Рё СЂРµС…РёРґСЂР°С†РёСЏ РїРµСЂРµСЃС‚СЂР°РёРІР°СЋС‚
    /// РєРѕР»Р»РµРєС†РёРё (Where/Append/ToArray), СЃСЃС‹Р»РєР° С‚РµСЂСЏРµС‚СЃСЏ РјРѕР»С‡Р°. РќРѕРІР°СЏ РєРѕРјР°РЅРґР° РІСЃРµРіРґР°
    /// СЃРѕР·РґР°С‘С‚ Р·Р°РїРёСЃСЊ СЃ grantedAt == version, РїРѕСЌС‚РѕРјСѓ СЃРѕРІРїР°РґРµРЅРёРµ СЃ СѓРЅР°СЃР»РµРґРѕРІР°РЅРЅРѕР№
    /// Р·Р°РїРёСЃСЊСЋ РїРѕРґРґРµР»Р°С‚СЊ РЅРµР»СЊР·СЏ.
    /// </summary>
    public static bool IsInherited(IAccessTarget target, IReadOnlyList<IAccessTarget> inherited)
        => target.ExpiresAt == 0
           && inherited.Any(existing =>
               existing.ExpiresAt == 0
               && existing.GrantedAt == target.GrantedAt
               && string.Equals(existing.Target, target.Target, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// AC3: Сѓ РєР°Р¶РґРѕРіРѕ РїСЂР°РІР°, Р’Р«Р”РђРќРќРћР“Рћ РєРѕРјР°РЅРґРѕР№, РѕР±СЏР·Р°С‚РµР»РµРЅ РєРѕРЅРµС‡РЅС‹Р№ СЃСЂРѕРє РїРѕР·Р¶Рµ РІС‹РґР°С‡Рё.
/// Legacy-Р·Р°РїРёСЃРё Р±РµР· СЃСЂРѕРєР°, СѓРЅР°СЃР»РµРґРѕРІР°РЅРЅС‹Рµ РѕС‚ Р°РіСЂРµРіР°С‚Р° РґРѕ РєРѕРЅС‚СЂР°РєС‚Р°, РЅРѕРІСѓСЋ РєРѕРјР°РЅРґСѓ
/// РЅРµ Р±Р»РѕРєРёСЂСѓСЋС‚: РїРѕ AC6 РѕРЅРё РЅРµ Р°РєС‚РёРІРЅС‹ Рё Р·Р°РјРµРЅСЏСЋС‚СЃСЏ РїСЂРё РїРµСЂРµРІС‹РґР°С‡Рµ.
/// РќРѕРІР°СЏ Р·Р°РїРёСЃСЊ Р±РµР· СЃСЂРѕРєР° РѕСЃС‚Р°С‘С‚СЃСЏ Р·Р°РїСЂРµС‰С‘РЅРЅРѕР№.
/// </summary>
internal sealed class AccessGrantExpiryValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(AccessGrantExpiryValidator);
    public string Reason => "AC3: expiresAt РѕР±СЏР·Р°С‚РµР»РµРЅ Рё РґРѕР»Р¶РµРЅ Р±С‹С‚СЊ Р±РѕР»СЊС€Рµ grantedAt";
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
                                 || LegacyTarget.IsInherited(target, inherited));
}

/// <summary>
/// AC5: С†РµР»Рё СѓРЅРёРєР°Р»СЊРЅС‹ РїРѕ СЃС‚СЂРѕРєРµ target РІРЅСѓС‚СЂРё РєРѕР»Р»РµРєС†РёРё; VO Рё throttle РІР°Р»РёРґРЅС‹.
/// Legacy-Р·Р°РїРёСЃСЊ Р±РµР· СЃСЂРѕРєР° С„РѕСЂРјСѓ С†РµР»Рё РЅРµ Р»РѕРјР°РµС‚: РѕРЅР° РЅРµ Р°РєС‚РёРІРЅР° РїРѕ AC6 Рё Р·Р°РјРµРЅСЏРµС‚СЃСЏ
/// РїСЂРё РїРµСЂРµРІС‹РґР°С‡Рµ. РќРѕРІР°СЏ РЅРµРІР°Р»РёРґРЅР°СЏ Р·Р°РїРёСЃСЊ Р·Р°РїСЂРµС‰РµРЅР°.
/// </summary>
internal sealed class AccessTargetsValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(AccessTargetsValidator);
    public string Reason => "target: РЅРµРІР°Р»РёРґРЅР°СЏ С†РµР»СЊ, throttle РёР»Рё РґСѓР±Р»СЊ Р°РєС‚РёРІРЅРѕР№/РёСЃС‚РѕСЂРёС‡РµСЃРєРѕР№ С†РµР»Рё";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        => ValidTargets(obj.Model.WriteAccess.Targets, obj.Aggregate.WriteAccess.Targets)
           && ValidTargets(obj.Model.ReadAccess.Targets, obj.Aggregate.ReadAccess.Targets);

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model
           && ValidTargets(model.WriteAccess.Targets, Array.Empty<IAccessTarget>())
           && ValidTargets(model.ReadAccess.Targets, Array.Empty<IAccessTarget>());

    private static bool ValidTargets(IReadOnlyList<IAccessTarget> targets, IReadOnlyList<IAccessTarget> inherited)
        => targets.All(target => AccessTarget.IsValid(target) || LegacyTarget.IsInherited(target, inherited))
           && targets.GroupBy(target => target.Target, StringComparer.OrdinalIgnoreCase).All(group => group.Count() == 1);
}

internal sealed class ThrottleGrantValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(ThrottleGrantValidator);
    public string Reason => "throttle: СЌРєСЃРїР»СѓР°С‚Р°С†РёРѕРЅРЅС‹Рµ Р»РёРјРёС‚С‹ РїСЂРё grant Р·Р°РґР°С‘С‚ С‚РѕР»СЊРєРѕ LM";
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
    public string Reason => "managers: managerRole/since РЅРµРІР°Р»РёРґРЅС‹ РёР»Рё СЃРїРёСЃРѕРє СЃРѕРґРµСЂР¶РёС‚ РґСѓР±Р»Рё";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        => Valid(obj.Model.Managers);

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model && Valid(model.Managers);

    private static bool Valid(IReadOnlyList<IAccessManager> managers)
        => managers.All(manager => AgentAccessIdentity.IsManagerRole(manager.ManagerRole) && manager.Since > 0)
           && managers.GroupBy(manager => manager.ManagerRole, StringComparer.OrdinalIgnoreCase).All(group => group.Count() == 1);
}

/// <summary>РћР±С‰Р°СЏ С„РѕСЂРјР° VO Рё СѓРЅРёРєР°Р»СЊРЅРѕСЃС‚СЊ (delegator, topicKind, topicId, topicProduct).</summary>
internal sealed class DelegationsValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(DelegationsValidator);
    public string Reason => "delegation: РЅРµРІР°Р»РёРґРЅР°СЏ С‚РµРјР°, revokedBy РёР»Рё РґСѓР±Р»СЊ РґРµР»РµРіР°С†РёРё";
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

/// <summary>AC3 Рё РёСЃС‚РѕС‡РЅРёРє delegator; AC2 РїСЂРѕРІРµСЂСЏРµС‚СЃСЏ Application РЅР°Рґ РїСЂР°РІР°РјРё РґРµР»РµРіР°С‚РѕСЂР°.</summary>
internal sealed class DelegateTopicValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(DelegateTopicValidator);
    public string Reason => "AC3: expiresAt РѕР±СЏР·Р°С‚РµР»РµРЅ Рё РґРѕР»Р¶РµРЅ Р±С‹С‚СЊ РІ Р±СѓРґСѓС‰РµРј; delegator РґРѕР»Р¶РµРЅ СЃРѕРІРїР°РґР°С‚СЊ СЃ SubjectName";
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

/// <summary>AC4: РѕС‚Р·С‹РІР°РµС‚ РґРµР»РµРіР°С‚РѕСЂ, РІР»Р°РґРµР»РµС† РёР»Рё LM; revokedBy Р±РµСЂС‘С‚СЃСЏ С‚РѕР»СЊРєРѕ РёР· SubjectName.</summary>
internal sealed class DelegationRevokerValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(DelegationRevokerValidator);
    public string Reason => "AC4: РѕС‚РѕР·РІР°С‚СЊ РґРµР»РµРіР°С†РёСЋ РјРѕРіСѓС‚ С‚РѕР»СЊРєРѕ РґРµР»РµРіР°С‚РѕСЂ, РІР»Р°РґРµР»РµС† РёР»Рё LM";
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
