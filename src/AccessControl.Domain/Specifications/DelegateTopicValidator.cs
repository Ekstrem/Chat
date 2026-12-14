using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Specifications;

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
