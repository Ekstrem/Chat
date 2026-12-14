using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Specifications;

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
