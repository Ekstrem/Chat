using Chat.Agents.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Agents.Domain.Specifications;

/// <summary>Запрещает изменить (product, role) уже существующего агента.</summary>
public sealed class AgentIdentityValidator : IBusinessOperationValidator<IAgents, IAgentAnemicModel>
{
    public string Name => nameof(AgentIdentityValidator);

    public string Reason => "product/role: доменная идентичность существующего агента неизменна";

    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IAgents, IAgentAnemicModel> obj)
    {
        var previous = obj.Aggregate.Root;
        var current = obj.Model.Root;
        var exists = !string.IsNullOrWhiteSpace(previous.Product) || !string.IsNullOrWhiteSpace(previous.Role);

        return !exists
               || (string.Equals(previous.Product, current.Product, StringComparison.Ordinal)
                   && string.Equals(previous.Role, current.Role, StringComparison.Ordinal));
    }

    public bool ValidateModel(IAnemicModel<IAgents> anemicModel)
        => anemicModel is IAgentAnemicModel;
}
