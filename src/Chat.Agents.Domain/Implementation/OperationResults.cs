using Chat.Agents.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;

namespace Chat.Agents.Domain.Implementation;

/// <summary>Успешная операция с предупреждением о скорректированной версии.</summary>
internal sealed class OperationWarningResult : AggregateResult<IAgents, IAgentAnemicModel>
{
    private readonly string _reason;

    public OperationWarningResult(
        BusinessOperationData<IAgents, IAgentAnemicModel> data,
        string reason) : base(data)
        => _reason = reason;

    public override DomainOperationResultEnum Result => DomainOperationResultEnum.WithWarnings;

    public override IEnumerable<string> Reason => new[] { _reason };
}
