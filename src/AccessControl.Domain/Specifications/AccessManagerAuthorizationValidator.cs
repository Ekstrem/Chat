using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Specifications;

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
