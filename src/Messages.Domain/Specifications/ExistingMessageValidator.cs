using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.Domain.Specifications;

internal sealed class ExistingMessageValidator : IBusinessOperationValidator<IChat, IChatAnemicModel>
{
    public string Name => nameof(ExistingMessageValidator);
    public string Reason => "message: сообщение не найдено";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IChat, IChatAnemicModel> obj)
        => obj.Aggregate.Text.Value.Length > 0;

    public bool ValidateModel(IAnemicModel<IChat> anemicModel)
        => anemicModel is IChatAnemicModel chat && chat.Text.Value.Length > 0;
}
