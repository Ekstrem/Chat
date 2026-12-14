using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Specifications;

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
