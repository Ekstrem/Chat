using Chat.Domain.Abstraction;
using Chat.InternalContracts;
using Chat.IntegrationTests;
using DigiTFactory.Libraries.SeedWorks.Events;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>
/// Регрессия D-01: jsonb round-trip на реальном PostgreSQL.
/// Ловит дефекты класса Npgsql/EnableDynamicJson/HasConversion, невидимые в InMemory.
/// </summary>
public sealed class JsonbRegressionTests : IClassFixture<PostgresFixture>
{
    private readonly PostgresFixture _fixture;

    public JsonbRegressionTests(PostgresFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Jsonb_SendMessage_Then_SearchByTo_Should_FindMessage()
    {
        var harness = _fixture.CreateHarness();
        var messageId = Guid.NewGuid();

        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@DO",
            "поиск по адресату через jsonb", null, null, null);

        await harness.Handler.ProjectAsync(result.Event);

        // search?to=@DO — исторический 500 из-за List<string>.Contains на jsonb
        var found = await harness.ReadDb.Messages
            .Where(row => row.To.Contains("@DO"))
            .ToListAsync();

        Assert.Contains(found, row => row.Id == messageId);
    }

    [Fact]
    public async Task Jsonb_SendMessage_Then_SearchByTo_WithMultipleAddressees_Should_FindMessage()
    {
        var harness = _fixture.CreateHarness();
        var messageId = Guid.NewGuid();

        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@DO + @TE",
            "два адресата", null, null, null);

        await harness.Handler.ProjectAsync(result.Event);

        var found = await harness.ReadDb.Messages
            .Where(row => row.To.Contains("@TE"))
            .FirstOrDefaultAsync();

        Assert.NotNull(found);
        Assert.Equal(messageId, found!.Id);
    }

    [Fact]
    public async Task Jsonb_SendMessage_Then_Verify_InboxRow_HasAllFields()
    {
        var harness = _fixture.CreateHarness();
        var messageId = Guid.NewGuid();

        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@DO",
            "проверка inbox jsonb", null, null, null);

        await harness.Handler.ProjectAsync(result.Event);

        var inboxRow = await harness.ReadDb.Inbox
            .FirstOrDefaultAsync(row => row.MessageId == messageId);

        Assert.NotNull(inboxRow);
        Assert.Equal("@DO", inboxRow!.Role);
        Assert.Equal("Chat", inboxRow.Product);
        Assert.Equal("проверка inbox jsonb", inboxRow.Text);
    }

    [Fact]
    public async Task Jsonb_SendMessage_With_Attachments_And_ExtendedFields_Should_Persist()
    {
        var harness = _fixture.CreateHarness();
        var messageId = Guid.NewGuid();
        var attachmentId = Guid.NewGuid();

        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@DO",
            "вложения и поля",
            new[] { attachmentId },
            null,
            new Dictionary<string, string> { ["key"] = "value" });

        await harness.Handler.ProjectAsync(result.Event);

        var message = await harness.ReadDb.Messages.FindAsync(messageId);
        Assert.NotNull(message);
        Assert.Contains(attachmentId, message!.Attachments);
        Assert.Equal("value", message.ExtendedFields["key"]);
    }
}

/// <summary>
/// Один PostgreSQL-контейнер на все тесты в классе.
/// </summary>
public sealed class PostgresFixture : IDisposable
{
    public PostgresFixture() { }

    public PostgresHarness CreateHarness() => new();

    public void Dispose() { }
}