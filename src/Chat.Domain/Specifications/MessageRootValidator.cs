using Chat.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Domain.Specifications;

/// <summary>Инвариант корня сообщения: product и role обязательны и не могут быть whitespace.</summary>
internal sealed class MessageRootValidator : IBusinessOperationValidator<IChat, IChatAnemicModel>
{
    public string Name => nameof(MessageRootValidator);

    public string Reason { get; private set; } = string.Empty;

    public DomainOperationResultEnum DomainResult { get; private set; } = DomainOperationResultEnum.Success;

    public bool IsSatisfiedBy(BusinessOperationData<IChat, IChatAnemicModel> obj)
    {
        var root = obj.Model.Root;
        var satisfied = !string.IsNullOrWhiteSpace(root.Product)
                        && !string.IsNullOrWhiteSpace(root.Role);

        DomainResult = satisfied ? DomainOperationResultEnum.Success : DomainOperationResultEnum.Exception;
        Reason = satisfied
            ? string.Empty
            : string.IsNullOrWhiteSpace(root.Product)
                ? "product: проект обязателен и не может быть whitespace"
                : "role: роль автора обязательна и не может быть whitespace";
        return satisfied;
    }

    public bool ValidateModel(IAnemicModel<IChat> anemicModel)
        => anemicModel is IChatAnemicModel chat
           && !string.IsNullOrWhiteSpace(chat.Root.Product)
           && !string.IsNullOrWhiteSpace(chat.Root.Role);
}
