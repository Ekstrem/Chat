using System.Text.RegularExpressions;
using Chat.Agents.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Agents.Domain.Specifications;

/// <summary>Проверяет обязательную доменную идентичность агента.</summary>
public sealed class AgentRootValidator : IBusinessOperationValidator<IAgents, IAgentAnemicModel>
{
    public string Name => nameof(AgentRootValidator);

    public string Reason => "product/role: обязательны; composite role not allowed";

    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAgents, IAgentAnemicModel> obj)
        => IsValid(obj.Model.Root);

    public bool ValidateModel(IAnemicModel<IAgents> anemicModel)
        => anemicModel is IAgentAnemicModel agent && IsValid(agent.Root);

    private static bool IsValid(IAgentRoot root)
        => !string.IsNullOrWhiteSpace(root.Product)
           && !string.IsNullOrWhiteSpace(root.Role)
           && Regex.IsMatch(root.Role, "^@[A-Za-z][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);
}
