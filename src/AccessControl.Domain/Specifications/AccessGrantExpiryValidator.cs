using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Specifications;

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
