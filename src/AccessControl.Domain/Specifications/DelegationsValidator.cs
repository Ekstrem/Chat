using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Specifications;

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
