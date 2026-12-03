using Chat.Agents.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Agents.Domain.Specifications;

/// <summary>Запрещает любые команды над терминально удалённым агентом.</summary>
public sealed class NotRemovedValidator : IBusinessOperationValidator<IAgents, IAgentAnemicModel>
{
    public string Name => nameof(NotRemovedValidator);

    public string Reason => "agent: роль снята владельцем; состояние Removed терминально";

    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAgents, IAgentAnemicModel> obj)
        => IsNotRemoved(obj.Aggregate);

    public bool ValidateModel(IAnemicModel<IAgents> anemicModel)
        => anemicModel is IAgentAnemicModel agent && IsNotRemoved(agent);

    private static bool IsNotRemoved(IAgentAnemicModel model)
        => model.State != AgentState.Removed;
}
