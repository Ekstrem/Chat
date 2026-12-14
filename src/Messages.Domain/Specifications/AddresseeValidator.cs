using Messages.Domain.Abstraction;
using Messages.Domain.Implementation;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.Domain.Specifications;

/// <summary>Инвариант адресата: непустой список валидных (product, role), без ALL+роль в одном product.</summary>
internal sealed class AddresseeValidator : IBusinessOperationValidator<IMessages, IMessagesAnemicModel>
{
    public string Name => nameof(AddresseeValidator);
    public string Reason => "to: невалидная адресация (product, role)";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IMessages, IMessagesAnemicModel> obj)
        => MessageAddressee.IsValid(obj.Model.Addressee, out _);

    public bool ValidateModel(IAnemicModel<IMessages> anemicModel)
        => anemicModel is IMessagesAnemicModel chat && MessageAddressee.IsValid(chat.Addressee, out _);
}
