using Chat.Agents.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Agents.Domain.Specifications;

/// <summary>Проверяет self-действие: SubjectName команды равен целевой роли.</summary>
public sealed class SelfAgentValidator : IBusinessOperationValidator<IAgents, IAgentAnemicModel>
{
    public string Name => nameof(SelfAgentValidator);

    public string Reason => "role: регистрацию сессии может изменять только сам агент (SubjectName != role)";

    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAgents, IAgentAnemicModel> obj)
        => IsSelf(obj.Model);

    public bool ValidateModel(IAnemicModel<IAgents> anemicModel)
        => anemicModel is IAgentAnemicModel agent && IsSelf(agent);

    private static bool IsSelf(IAgentAnemicModel model)
        => string.Equals(model.SubjectName, model.Root.Role, StringComparison.Ordinal);
}
