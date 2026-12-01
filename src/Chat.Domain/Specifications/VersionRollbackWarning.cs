using Chat.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;

namespace Chat.Domain.Specifications;

/// <summary>Corrective policy: stale-версия повышена до previous+1, операция успешна с предупреждением.</summary>
internal sealed class VersionRollbackWarning : IBusinessOperationSpecification<IChat, IChatAnemicModel>
{
    public VersionRollbackWarning(long requested, long adjusted)
    {
        Reason = $"version: входная метка {requested} не монотонна; использована {adjusted} (previous+1)";
    }

    public string Reason { get; }

    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.WithWarnings;

    public bool IsSatisfiedBy(BusinessOperationData<IChat, IChatAnemicModel> obj) => false;
}
