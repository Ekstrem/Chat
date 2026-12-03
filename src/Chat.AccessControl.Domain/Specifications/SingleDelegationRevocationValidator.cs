using Chat.AccessControl.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.AccessControl.Domain.Specifications;

/// <summary>RevokeDelegation обязан изменить ровно одну запись; отсутствие и неоднозначность отклоняются.</summary>
internal sealed class SingleDelegationRevocationValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(SingleDelegationRevocationValidator);
    public string Reason => "delegation: запись не найдена или ключ не даёт однозначный отзыв";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
        => obj.Model.Delegations.Count(candidate =>
               candidate.RevokedAt == obj.Model.Version
               && candidate.RevokedBy == obj.Model.SubjectName
               && obj.Aggregate.Delegations.All(original => !ReferenceEquals(original, candidate))) == 1;

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model
           && model.Delegations.Count(delegation =>
               delegation.RevokedAt == model.Version
               && delegation.RevokedBy == model.SubjectName) == 1;
}
