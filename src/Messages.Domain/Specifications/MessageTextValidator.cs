using Messages.Domain.Abstraction;
using Messages.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.Domain.Specifications;

internal sealed class MessageTextValidator : IBusinessOperationValidator<IChat, IChatAnemicModel>
{
    public string Name => nameof(MessageTextValidator);
    public string Reason => "text: текст обязателен, ≤ 32 КБ UTF-8, без BOM и символов-заменителей";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IChat, IChatAnemicModel> obj)
        => MessageText.TryCreate(obj.Model.Text.Value, out _, out _);

    public bool ValidateModel(IAnemicModel<IChat> anemicModel)
        => anemicModel is IChatAnemicModel chat && MessageText.TryCreate(chat.Text.Value, out _, out _);
}
