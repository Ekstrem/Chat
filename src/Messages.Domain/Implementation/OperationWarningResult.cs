using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;

namespace Messages.Domain.Implementation;

/// <summary>Успешная операция с corrective warning.</summary>
internal sealed class OperationWarningResult : AggregateResult<IMessages, IMessagesAnemicModel>
{
    private readonly string _reason;

    public OperationWarningResult(
        BusinessOperationData<IMessages, IMessagesAnemicModel> data,
        string reason) : base(data)
        => _reason = reason;

    public override DomainOperationResultEnum Result => DomainOperationResultEnum.WithWarnings;
    public override IEnumerable<string> Reason => new[] { _reason };
}
