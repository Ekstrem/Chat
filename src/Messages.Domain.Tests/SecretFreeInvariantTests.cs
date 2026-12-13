using Messages.Domain.Abstraction;
using DigiTFactory.Libraries.SeedWorks.Result;
using Xunit;

namespace Messages.Domain.Tests;

/// <summary>
/// Инвариант 4 AC: текст не содержит секретов.
/// eventstorming/06-scenarios.md S5 «защита».
/// Детектируются GitHub-токены, SSH-ключи, AWS-ключи, JWT.
/// Ключевые слова «token=», «password=» не детектируются.
/// </summary>
public sealed class SecretFreeInvariantTests
{
    [Theory]
    [InlineData("ghp_abc123def456ghi789jkl012mno345pqr678stu")]
    [InlineData("мой токен ghp_aaaaaaaaabbbbbbbbbbccccccccccddddeeeeff")]
    [InlineData("github_pat_11AAAAAAAABBBBBBBBBBCCCCCCCCCC_DD")]
    public void SecretFree_When_GitHubTokenPresent_Should_Reject(string text)
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", text, null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
        Assert.Contains(result.Reason, reason => reason.Contains("секрет", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----")]
    [InlineData("вот ключ: -----BEGIN RSA PRIVATE KEY-----")]
    [InlineData("-----BEGIN EC PRIVATE KEY-----")]
    public void SecretFree_When_SshPrivateKey_Should_Reject(string text)
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", text, null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Theory]
    [InlineData("AKIA1234567890ABCDEF")]
    [InlineData("ключ: AKIAZYXWVUTSRQPONMLK")]
    public void SecretFree_When_AwsAccessKey_Should_Reject(string text)
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", text, null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Theory]
    [InlineData("eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XkL4C8fftswBfXwTyzqU")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XkL4C8fftswBfXwTyzqU")]
    public void SecretFree_When_JwtToken_Should_Reject(string text)
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", text, null, null, null);

        Assert.Equal(DomainOperationResultEnum.Exception, result.Result);
    }

    [Theory]
    [InlineData("используй token=abc123 для авторизации")]
    [InlineData("пароль=notreal — это тестовый пример")]
    [InlineData("password=example — не секрет")]
    [InlineData("secret=test — учебный стенд")]
    [InlineData("api_key=demo-key-for-testing")]
    public void SecretFree_When_InstructionalKeywords_Should_Accept(string text)
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", text, null, null, null);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
    }

    [Fact]
    public void SecretFree_When_RegularText_Should_Accept()
    {
        var result = MessageFixture.EmptyAggregate().SendMessage(
            MessageFixture.Command("SendMessage"), MessageFixture.Product, MessageFixture.Role,
            "@DO", "обычное сообщение без секретов", null, null, null);

        Assert.Equal(DomainOperationResultEnum.Success, result.Result);
    }
}