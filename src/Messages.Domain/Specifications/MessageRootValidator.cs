using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.Domain.Specifications;

internal sealed class MessageRootValidator : IBusinessOperationValidator<IMessages, IMessagesAnemicModel>
{
    public string Name => nameof(MessageRootValidator);
    public string Reason => "product/role: проект и роль автора обязательны и не могут быть whitespace";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IMessages, IMessagesAnemicModel> obj)
        => IsValid(obj.Model.Root);

    public bool ValidateModel(IAnemicModel<IMessages> anemicModel)
        => anemicModel is IMessagesAnemicModel chat && IsValid(chat.Root);

    private static bool IsValid(IMessageRoot root)
        => !string.IsNullOrWhiteSpace(root.Product) && !string.IsNullOrWhiteSpace(root.Role);
}
