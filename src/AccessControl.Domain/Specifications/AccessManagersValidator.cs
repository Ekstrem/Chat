using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Specifications;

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
