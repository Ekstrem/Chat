using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;

namespace Messages.Domain.Implementation;

/// <summary>Отказ операции с точной причиной, без stateful specification.</summary>
internal sealed class FailedOperationResult : AggregateResult<IMessages, IMessagesAnemicModel>
{
    private readonly string _reason;

    public FailedOperationResult(
        BusinessOperationData<IMessages, IMessagesAnemicModel> data,
        string reason) : base(data)
        => _reason = reason;

    public override DomainOperationResultEnum Result => DomainOperationResultEnum.Exception;
    public override IEnumerable<string> Reason => new[] { _reason };
}
