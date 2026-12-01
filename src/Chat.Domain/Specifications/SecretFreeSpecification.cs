using System.Text.RegularExpressions;
using Chat.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Definition;
using DigiTFactory.Libraries.SeedWorks.Invariants;
using DigiTFactory.Libraries.SeedWorks.Result;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;

namespace Chat.Domain.Specifications;

/// <summary>
/// Инвариант 4 AC: текст сообщения не должен содержать секретов.
/// Детектируются высокоуверенные форматы: GitHub-токены, SSH-ключи, AWS-ключи, JWT.
/// Ключевые слова («token=», «password=») НЕ детектируются — в instructional-контексте легитимны.
/// </summary>
internal sealed class SecretFreeSpecification : IBusinessOperationValidator<IChat, IChatAnemicModel>
{
    public string Name => nameof(SecretFreeSpecification);

    public string Reason { get; private set; } = string.Empty;

    public DomainOperationResultEnum DomainResult { get; private set; } = DomainOperationResultEnum.Success;

    /// <summary>GitHub personal access tokens (classic + fine-grained).</summary>
    private static readonly Regex GitHubToken = new(
        @"\bghp_[A-Za-z0-9]{36,}\b|\bgithub_pat_[A-Za-z0-9_]{22,}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>SSH private key blocks.</summary>
    private static readonly Regex SshPrivateKey = new(
        @"-----BEGIN (OPENSSH|RSA|DSA|EC|PGP) PRIVATE KEY-----",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>AWS IAM access keys.</summary>
    private static readonly Regex AwsAccessKey = new(
        @"\bAKIA[0-9A-Z]{16}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>JWT-подобные токены: три base64url-сегмента через точку. Header ≥10 (минимальный {"alg":"HS256"}).</summary>
    private static readonly Regex JwtToken = new(
        @"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{20,}\.[A-Za-z0-9_-]{20,}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public bool IsSatisfiedBy(BusinessOperationData<IChat, IChatAnemicModel> obj)
    {
        var text = obj.Model.Text.Value;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (GitHubToken.IsMatch(text))
        {
            Reason = "text: обнаружен GitHub-токен — секреты в чате запрещены (ротация обязательна)";
            DomainResult = DomainOperationResultEnum.Exception;
            return false;
        }

        if (SshPrivateKey.IsMatch(text))
        {
            Reason = "text: обнаружен приватный SSH-ключ — секреты в чате запрещены (ротация обязательна)";
            DomainResult = DomainOperationResultEnum.Exception;
            return false;
        }

        if (AwsAccessKey.IsMatch(text))
        {
            Reason = "text: обнаружен AWS access key — секреты в чате запрещены (ротация обязательна)";
            DomainResult = DomainOperationResultEnum.Exception;
            return false;
        }

        if (JwtToken.IsMatch(text))
        {
            Reason = "text: обнаружен JWT-подобный токен — секреты в чате запрещены (ротация обязательна)";
            DomainResult = DomainOperationResultEnum.Exception;
            return false;
        }

        DomainResult = DomainOperationResultEnum.Success;
        return true;
    }

    public bool ValidateModel(IAnemicModel<IChat> anemicModel)
    {
        if (anemicModel is not IChatAnemicModel chat || string.IsNullOrWhiteSpace(chat.Text.Value))
        {
            return true;
        }

        return !GitHubToken.IsMatch(chat.Text.Value)
               && !SshPrivateKey.IsMatch(chat.Text.Value)
               && !AwsAccessKey.IsMatch(chat.Text.Value)
               && !JwtToken.IsMatch(chat.Text.Value);
    }
}