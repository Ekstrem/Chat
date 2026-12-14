using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Specifications;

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
