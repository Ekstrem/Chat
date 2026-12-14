using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Specifications;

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
