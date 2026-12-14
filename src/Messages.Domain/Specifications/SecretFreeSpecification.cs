using System.Text.RegularExpressions;
using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Messages.Domain.Specifications;

/// <summary>Инвариант 4: высокоуверенные секреты запрещены; keyword-примеры разрешены.</summary>
internal sealed class SecretFreeSpecification : IBusinessOperationValidator<IMessages, IMessagesAnemicModel>
{
    public string Name => nameof(SecretFreeSpecification);
    public string Reason => "text: обнаружен секрет — секреты запрещены (ротация обязательна)";
    public DomainOperationResultEnum DomainResult => DomainOperationResultEnum.Exception;

    public bool IsSatisfiedBy(BusinessOperationData<IMessages, IMessagesAnemicModel> obj)
        => IsSecretFree(obj.Model.Text.Value);

    public bool ValidateModel(IAnemicModel<IMessages> anemicModel)
        => anemicModel is not IMessagesAnemicModel chat || IsSecretFree(chat.Text.Value);

    private static bool IsSecretFree(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        return !Regex.IsMatch(text, @"\bghp_[A-Za-z0-9]{36,}\b|\bgithub_pat_[A-Za-z0-9_]{22,}\b", RegexOptions.CultureInvariant)
               && !Regex.IsMatch(text, @"-----BEGIN (OPENSSH|RSA|DSA|EC|PGP) PRIVATE KEY-----", RegexOptions.CultureInvariant)
               && !Regex.IsMatch(text, @"\bAKIA[0-9A-Z]{16}\b", RegexOptions.CultureInvariant)
               && !Regex.IsMatch(text, @"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{20,}\.[A-Za-z0-9_-]{20,}\b", RegexOptions.CultureInvariant);
    }
}
