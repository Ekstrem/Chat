using Chat.Agents.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Agents.Domain.Specifications;

/// <summary>Проверяет единственную активную связь и непустой sessionId в Bound.</summary>
public sealed class SessionBindingValidator : IBusinessOperationValidator<IAgents, IAgentAnemicModel>
{
    public string Name => nameof(SessionBindingValidator);

    public string Reason => "sessionId: Bound требует непустой sessionId; Unbound/Removed не содержат SessionBinding";

    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAgents, IAgentAnemicModel> obj)
        => IsValid(obj.Model);

    public bool ValidateModel(IAnemicModel<IAgents> anemicModel)
        => anemicModel is IAgentAnemicModel agent && IsValid(agent);

    private static bool IsValid(IAgentAnemicModel model)
        => model.State == AgentState.Bound
            ? model.SessionBinding is not null && !string.IsNullOrWhiteSpace(model.SessionBinding.SessionId)
            : model.SessionBinding is null;
}
