using AccessControl.Domain.Abstraction;
using AccessControl.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace AccessControl.Domain.Specifications;

internal sealed class ThrottleGrantValidator : IBusinessOperationValidator<IAccessControl, IAgentAccessAnemicModel>
{
    public string Name => nameof(ThrottleGrantValidator);
    public string Reason => "throttle: СЌРєСЃРїР»СѓР°С‚Р°С†РёРѕРЅРЅС‹Рµ Р»РёРјРёС‚С‹ РїСЂРё grant Р·Р°РґР°С‘С‚ С‚РѕР»СЊРєРѕ LM";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAccessControl, IAgentAccessAnemicModel> obj)
    {
        var changed = obj.Model.WriteAccess.Targets.Concat(obj.Model.ReadAccess.Targets)
            .Where(target => target.Throttle is not null)
            .Where(target => !ContainsReference(obj.Aggregate.WriteAccess.Targets, target)
                             && !ContainsReference(obj.Aggregate.ReadAccess.Targets, target));
        return AgentAccessIdentity.IsLm(obj.Model.SubjectName) || !changed.Any();
    }

    public bool ValidateModel(IAnemicModel<IAccessControl> anemicModel)
        => anemicModel is IAgentAccessAnemicModel model
           && (AgentAccessIdentity.IsLm(model.SubjectName)
               || model.WriteAccess.Targets.Concat(model.ReadAccess.Targets).All(target => target.Throttle is null));

    private static bool ContainsReference(IEnumerable<IAccessTarget> targets, IAccessTarget expected)
        => targets.Any(target => ReferenceEquals(target, expected));
}
