using Chat.IntegrationTests;
using DigiTFactory.Libraries.SeedWorks.Events;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>
/// Регрессия D-01: миграции и jsonb round-trip на чистом реальном PostgreSQL.
/// </summary>
public sealed class JsonbRegressionTests
{
    [Fact]
    public async Task Jsonb_SendMessage_Then_SearchByTo_Should_FindMessage()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();

        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@DO",
            "поиск по адресату через jsonb", null, null, null);

        await harness.Handler.ProjectAsync(result.Event);

        var found = await harness.ReadDb.Messages
            .SingleOrDefaultAsync(row => row.Id == messageId);

        Assert.NotNull(found);
        Assert.Contains(found.To, item => item.Role == "@DO");
    }

    [Fact]
    public async Task Jsonb_SendMessage_Then_SearchByTo_WithMultipleAddressees_Should_FindMessage()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();

        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@DO + @TE",
            "два адресата", null, null, null);

        await harness.Handler.ProjectAsync(result.Event);

        var found = await harness.ReadDb.Messages
            .SingleOrDefaultAsync(row => row.Id == messageId);

        Assert.NotNull(found);
        Assert.Contains(found.To, item => item.Role == "@TE");
    }

    [Fact]
    public async Task Jsonb_SendMessage_Then_Verify_InboxRow_HasAllFields()
    {
        await using var harness = await PostgresHarness.CreateAsync();
        var messageId = Guid.NewGuid();

        var result = PostgresHarness.EmptyAggregate(messageId).SendMessage(
            CommandToAggregate.Commit(Guid.NewGuid(), "SendMessage", "@BE"),
            "Chat", "@BE", "@DO",
            "проверка inbox jsonb", null, null, null);

        await harness.Handler.ProjectAsync(result.Event);

        var inboxRow = await harness.ReadDb.Inbox
            .SingleOrDefaultAsync(row => row.MessageId == messageId);

        Assert.NotNull(inboxRow);
        Assert.Equal("@DO", inboxRow!.Role);
        Assert.Equal("Chat", inboxRow.Product);
        Assert.Equal("проверка inbox jsonb", inboxRow.Text);
    }

    [Fact]
    public async Task Jsonb_SendMessage_With_Attachments_And_ExtendedFields_Should_Persist()
    {
        await using var harness = await PostgresHarness.CreateAsync();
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
