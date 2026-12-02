using Chat.Application.Queries;
using Chat.Domain;
using Chat.InternalContracts;
using DigiTFactory.Libraries.ReadRepository.Postgres;
using DigiTFactory.Libraries.SeedWorks.Events;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>QG-706: ScanSecrets — пост-скан ленты с маскированием значений.</summary>
public sealed class ScanSecretsTests
{
    [Fact]
    public async Task ScanSecrets_When_SecretPresent_Should_ReportWithMask()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        await InsertMessageAsync(harness, messageId, "мой токен ghp_abc123def456ghi789jkl012mno345pqr678stu");

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        Assert.Equal(1, report.ScannedCount);
        Assert.False(report.Incomplete);
        var finding = Assert.Single(report.Findings);
        Assert.Equal(messageId, finding.MessageId);
        Assert.Equal("format.ghp", finding.PatternId);
        Assert.Equal("high", finding.Severity);
        Assert.Contains("••••", finding.Excerpt);
        Assert.DoesNotContain("ghp_abc123", finding.Excerpt);
    }

    [Fact]
    public async Task ScanSecrets_When_KeywordSecret_Should_ReportMedium()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "используй password=mySecret123 для входа", null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        var finding = Assert.Single(report.Findings, f => f.PatternId == "keyword.secret");
        Assert.Equal("medium", finding.Severity);
        Assert.DoesNotContain("mySecret123", finding.Excerpt);
    }

    [Fact]
    public async Task ScanSecrets_When_CleanText_Should_ReturnEmpty()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var result = PostgresHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "обычное сообщение без секретов", null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        Assert.Empty(report.Findings);
        Assert.Equal(1, report.ScannedCount);
    }

    [Fact]
    public async Task ScanSecrets_When_LimitExceeded_Should_SetIncomplete()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        for (var i = 0; i < 5; i++)
        {
            var result = PostgresHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
                CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000 + i),
                "Chat", "@BE", "@DO", $"msg-{i}", null, null, null);
            await harness.Handler.ProjectAsync(result.Event);
        }

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(Limit: 3), CancellationToken.None);

        Assert.True(report.Incomplete);
        Assert.Equal(3, report.ScannedCount);
    }

    [Fact]
    public async Task ScanSecrets_When_PasswordWithSpaces_Should_MaskEntireValue()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "password=correct horse battery staple", null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        var finding = Assert.Single(report.Findings, f => f.PatternId == "keyword.secret");
        Assert.DoesNotContain("correct", finding.Excerpt);
        Assert.DoesNotContain("horse", finding.Excerpt);
        Assert.DoesNotContain("battery", finding.Excerpt);
        Assert.DoesNotContain("staple", finding.Excerpt);
        Assert.Contains("••••", finding.Excerpt);
    }

    [Fact]
    public async Task ScanSecrets_When_QuotedApiKey_Should_MaskEntireValue()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "api_key=\"AbC123 XyZ789 QqR456\"", null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        var finding = Assert.Single(report.Findings, f => f.PatternId == "keyword.secret");
        Assert.DoesNotContain("AbC123", finding.Excerpt);
        Assert.DoesNotContain("XyZ789", finding.Excerpt);
        Assert.DoesNotContain("QqR456", finding.Excerpt);
        Assert.Contains("••••", finding.Excerpt);
    }

    [Fact]
    public async Task ScanSecrets_When_ColonPassword_Should_Detect()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "password: mySecret123", null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        Assert.Single(report.Findings, f => f.PatternId == "keyword.secret");
    }

    [Fact]
    public async Task ScanSecrets_When_JsonPassword_Should_Detect()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "{\"password\":\"mySecret123\"}", null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        Assert.Single(report.Findings, f => f.PatternId == "keyword.secret");
    }

    [Fact]
    public async Task ScanSecrets_When_ShortJwtSignature_Should_Detect()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc", null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        Assert.Single(report.Findings, f => f.PatternId == "format.jwt");
    }

    [Fact]
    public async Task ScanSecrets_When_ContextAfterValue_Should_PreserveContext()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "password=Short1 then the deploy finished at 5pm", null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        var finding = Assert.Single(report.Findings, f => f.PatternId == "keyword.secret");
        Assert.DoesNotContain("Short1", finding.Excerpt);
        // Контекст после значения должен сохраниться (не over-mask).
        Assert.Contains("deploy", finding.Excerpt);
    }

    [Fact]
    public async Task ScanSecrets_When_TwoSecretsInOneMessage_Should_ReportBoth()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "password=First1 and token=Second2", null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        var findings = report.Findings.Where(f => f.PatternId == "keyword.secret").ToList();
        Assert.Equal(2, findings.Count);
        Assert.Contains(findings, f => f.Excerpt.Contains("password"));
        Assert.Contains(findings, f => f.Excerpt.Contains("token"));

        // КРИТИЧЕСКИЙ ТЕСТ: в КАЖДОМ excerpt нет ни First1, ни Second2 (оба значения замаскированы).
        foreach (var finding in findings)
        {
            Assert.DoesNotContain("First1", finding.Excerpt);
            Assert.DoesNotContain("Second2", finding.Excerpt);
        }
    }

    [Fact]
    public async Task ScanSecrets_When_ThreeSecrets_Should_MaskAllInEachExcerpt()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "password=A1;user=b;token=C3", null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        var findings = report.Findings.Where(f => f.PatternId == "keyword.secret").ToList();
        Assert.Equal(2, findings.Count); // password и token (user не в паттернах)
        foreach (var finding in findings)
        {
            Assert.DoesNotContain("A1", finding.Excerpt);
            Assert.DoesNotContain("C3", finding.Excerpt);
        }
    }

    [Fact]
    public async Task ScanSecrets_When_CrossPatternSecrets_Should_MaskAllInAllExcerpts()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        await InsertMessageAsync(harness, messageId, "password=KwSecret1 and ghp_abc123def456ghi789jkl012mno345pqr678stu");

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        // В КАЖДОМ excerpt (всех паттернов) не должно быть ни KwSecret1, ни ghp_...
        foreach (var finding in report.Findings)
        {
            Assert.DoesNotContain("KwSecret1", finding.Excerpt);
            Assert.DoesNotContain("ghp_abc123", finding.Excerpt);
        }
    }

    [Fact]
    public async Task ScanSecrets_When_BearerAndPassword_Should_MaskAll()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", "Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc password=PwSecret3", null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        foreach (var finding in report.Findings)
        {
            Assert.DoesNotContain("PwSecret3", finding.Excerpt);
        }
    }

    [Fact]
    public async Task ScanSecrets_When_PemKeyWithBody_Should_MaskEntireBody()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var pemKey = "-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAABG5vbmUAAAAEbm9uZQAAAAAAAAABAAABFwAAAAdzc2gtcn\n-----END OPENSSH PRIVATE KEY-----";
        await InsertMessageAsync(harness, messageId, pemKey);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        var finding = Assert.Single(report.Findings, f => f.PatternId == "format.ssh_key");
        Assert.DoesNotContain("b3BlbnNzaC1rZXktdjE", finding.Excerpt);
    }

    [Fact]
    public async Task ScanSecrets_When_Base64BlockWithoutHeader_Should_Detect()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var base64 = "b3BlbnNzaC1rZXktdjEAAAAABG5vbmUAAAAEbm9uZQAAAAAAAAABAAABFwAAAAdzc2gtcnNhAAAADwAAAAZ3NzaC1yc2E=";
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", base64, null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        Assert.Single(report.Findings, f => f.PatternId == "format.base64");
    }

    [Fact]
    public async Task ScanSecrets_When_Sha256Hex_Should_NotDetect()
    {
        // sha256-hex — не base64, не секрет. Negative lookahead исключает чисто-hex.
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var sha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", sha256, null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        Assert.DoesNotContain(report.Findings, f => f.PatternId == "format.base64");
    }

    [Fact]
    public async Task ScanSecrets_When_Base64ContainsPlusSlashOrPadding_Should_Detect()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var cases = new[]
        {
            string.Concat(Enumerable.Repeat("Q+", 32)),       // ровно 64, '+' внутри
            string.Concat(Enumerable.Repeat("a/", 32)),       // ровно 64, '/' после hex-символа
            "xyz" + new string('D', 61) + "==",             // padding
            new string('A', 62) + "+/"                       // hex-префикс, затем '+'
        };

        for (var index = 0; index < cases.Length; index++)
        {
            var base64 = cases[index];
            var product = $"Chat-{index}";
            var result = PostgresHarness.EmptyAggregate(Guid.NewGuid()).SendMessage(
                CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
                product, "@BE", "@DO", base64, null, null, null);
            await harness.Handler.ProjectAsync(result.Event);

            var report = await handler.Handle(new ScanSecretsQuery(Product: product), CancellationToken.None);

            var finding = Assert.Single(report.Findings, f => f.PatternId == "format.base64");
            Assert.DoesNotContain(base64, finding.Excerpt);
        }
    }

    [Fact]
    public async Task ScanSecrets_When_LongPrefixBeforePassword_Should_NotDetect()
    {
        // Осознанный пропуск: XXXpassword= — не отдельное ключевое слово (mypassword= не секрет).
        // lookbehind (?<![A-Za-z]) корректно отклоняет буквенный префикс.
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();
        var text = new string('X', 60) + "password=mySecret123";
        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE", 1000),
            "Chat", "@BE", "@DO", text, null, null, null);
        await harness.Handler.ProjectAsync(result.Event);

        var handler = new ScanSecretsHandler(
            new PostgresReadRepository<IChat, MessageReadModel>(harness.ReadDb));
        var report = await handler.Handle(new ScanSecretsQuery(), CancellationToken.None);

        // keyword.secret НЕ должен срабатывать — буквенный префикс перед password.
        Assert.DoesNotContain(report.Findings, f => f.PatternId == "keyword.secret");
    }

    private static async Task InsertMessageAsync(PostgresHarness harness, Guid messageId, string text)
    {
        // Пост-скан проверяет уже существующие исторические данные; инвариант отправки обходим
        // намеренно, потому что новые высокоуверенные секреты обязаны отклоняться.
        await harness.ReadDb.Messages.AddAsync(new MessageReadModel
        {
            Id = messageId,
            Product = "Chat",
            Role = "@BE",
            Timestamp = 1000,
            Version = 1000,
            Text = text,
            To = new List<AddresseeView> { new() { Product = "Chat", Role = "@DO" } }
        });
        await harness.ReadDb.SaveChangesAsync();
    }
}
