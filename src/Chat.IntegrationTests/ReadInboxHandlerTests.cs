using Chat.Application.Queries;
using Chat.Domain;
using Chat.InternalContracts;
using Chat.Storage;
using DigiTFactory.Libraries.ReadRepository.Postgres;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>Регрессии курсора и широковещательных строк ReadInbox на уровне query handler.</summary>
public sealed class ReadInboxHandlerTests
{
    [Fact]
    public async Task ReadInbox_When_NewerProductIsFilteredFirst_ShouldKeepOlderChatUnread()
    {
        await using var db = CreateDb();
        const string role = "@DO";
        var chatId = Guid.NewGuid();
        var xdiaryId = Guid.NewGuid();
        db.Inbox.AddRange(
            InboxRow(role, chatId, "Chat", 100, "старое Chat"),
            InboxRow(role, xdiaryId, "XDiary", 200, "новое XDiary"));
        await db.SaveChangesAsync();
        var handler = CreateHandler(db);

        var filtered = await handler.Handle(new ReadInboxQuery(role, "XDiary"), CancellationToken.None);

        Assert.Equal(xdiaryId, Assert.Single(filtered.Messages).MessageId);
        Assert.Null(filtered.Since);
        Assert.Equal(200, filtered.ReadUpTo);
        Assert.Equal(200, await db.LastRead
            .Where(row => row.Role == role && row.Product == "XDiary")
            .Select(row => row.LastReadAt)
            .SingleAsync());
        Assert.False(await db.LastRead.AnyAsync(row => row.Role == role && row.Product == "Chat"));

        var all = await handler.Handle(new ReadInboxQuery(role), CancellationToken.None);

        Assert.Equal(new[] { chatId, xdiaryId }, all.Messages.Select(message => message.MessageId).ToArray());
        Assert.Equal(200, all.ReadUpTo);
        Assert.Equal(200, await db.LastRead.Where(row => row.Role == role && row.Product == string.Empty)
            .Select(row => row.LastReadAt).SingleAsync());
    }

    [Fact]
    public async Task ReadInbox_When_ProductsShareRole_Should_AdvanceCursorsIndependently()
    {
        await using var db = CreateDb();
        const string role = "@BE";
        var oldChat = Guid.NewGuid();
        var xdiary = Guid.NewGuid();
        var newChat = Guid.NewGuid();
        db.Inbox.AddRange(
            InboxRow(role, oldChat, "Chat", 100, "старое Chat"),
            InboxRow(role, xdiary, "XDiary", 200, "XDiary"),
            InboxRow(role, newChat, "Chat", 300, "новое Chat"));
        await db.SaveChangesAsync();
        var handler = CreateHandler(db);

        var firstChat = await handler.Handle(new ReadInboxQuery(role, "Chat"), CancellationToken.None);
        var firstXdiary = await handler.Handle(new ReadInboxQuery(role, "XDiary"), CancellationToken.None);
        var secondXdiary = await handler.Handle(new ReadInboxQuery(role, "XDiary"), CancellationToken.None);
        var secondChat = await handler.Handle(new ReadInboxQuery(role, "Chat"), CancellationToken.None);

        Assert.Equal(new[] { oldChat, newChat }, firstChat.Messages.Select(row => row.MessageId).ToArray());
        Assert.Equal(xdiary, Assert.Single(firstXdiary.Messages).MessageId);
        Assert.Empty(secondXdiary.Messages);
        Assert.Empty(secondChat.Messages);
        Assert.Equal(300, secondChat.ReadUpTo);
        Assert.Equal(300, secondChat.StoreVersion);
        Assert.Equal(200, secondXdiary.ReadUpTo);
        Assert.Equal(200, secondXdiary.StoreVersion);
        Assert.Equal(2, await db.LastRead.CountAsync(row => row.Role == role));
    }

    [Fact]
    public async Task ReadInbox_When_MessageTargetsChat_Should_NotAppearInXdiary()
    {
        await using var db = CreateDb();
        const string role = "@LM";
        var messageId = Guid.NewGuid();
        db.Inbox.Add(InboxRow(role, messageId, "Chat", 100, "Chat LM → XDiary LM"));
        await db.SaveChangesAsync();
        var handler = CreateHandler(db);

        var unfiltered = await handler.Handle(new ReadInboxQuery(role), CancellationToken.None);
        var chat = await handler.Handle(new ReadInboxQuery(role, "Chat"), CancellationToken.None);
        var xdiary = await handler.Handle(new ReadInboxQuery(role, "XDiary"), CancellationToken.None);

        Assert.Equal(messageId, Assert.Single(unfiltered.Messages).MessageId);
        Assert.Equal(messageId, Assert.Single(chat.Messages).MessageId);
        Assert.Empty(xdiary.Messages);
    }

    [Fact]
    public async Task ReadInbox_When_OnlyBroadcastExists_ShouldReturnItToBothRoles()
    {
        await using var db = CreateDb();
        var messageId = Guid.NewGuid();
        db.Inbox.Add(InboxRow("ALL", messageId, "Chat", 300, "всем ролям"));
        await db.SaveChangesAsync();
        var handler = CreateHandler(db);

        var first = await handler.Handle(new ReadInboxQuery("@DO", "Chat"), CancellationToken.None);
        var second = await handler.Handle(new ReadInboxQuery("@TE", "Chat"), CancellationToken.None);
        var crossProduct = await handler.Handle(new ReadInboxQuery("@DO"), CancellationToken.None);

        Assert.Equal(messageId, Assert.Single(first.Messages).MessageId);
        Assert.Equal(messageId, Assert.Single(second.Messages).MessageId);
        Assert.Empty(crossProduct.Messages);
        Assert.Equal(300, first.ReadUpTo);
        Assert.Equal(300, second.ReadUpTo);
    }

    [Fact]
    public async Task ReadInbox_When_AllTargetsXDiary_Should_IsolateProductsAndCrossMode()
    {
        await using var db = CreateDb();
        var allXd = Guid.NewGuid();
        var allChat = Guid.NewGuid();
        var directXd = Guid.NewGuid();
        db.Inbox.AddRange(
            InboxRow("ALL", allXd, "XDiary", 300, "всем XDiary"),
            InboxRow("ALL", allChat, "Chat", 400, "всем Chat"),
            InboxRow("@DO", directXd, "XDiary", 250, "прямой DO XDiary"));
        await db.SaveChangesAsync();
        var handler = CreateHandler(db);

        var xdDo = await handler.Handle(new ReadInboxQuery("@DO", "XDiary"), CancellationToken.None);
        var xdTe = await handler.Handle(new ReadInboxQuery("@TE", "XDiary"), CancellationToken.None);
        var chatDo = await handler.Handle(new ReadInboxQuery("@DO", "Chat"), CancellationToken.None);
        var crossDo = await handler.Handle(new ReadInboxQuery("@DO"), CancellationToken.None);

        Assert.Equal(new[] { directXd, allXd }, xdDo.Messages.Select(row => row.MessageId).ToArray());
        Assert.Equal(allXd, Assert.Single(xdTe.Messages).MessageId);
        Assert.Equal(allChat, Assert.Single(chatDo.Messages).MessageId);
        Assert.Equal(directXd, Assert.Single(crossDo.Messages).MessageId);
    }

    private static ReadDbContext CreateDb()
        => new(new DbContextOptionsBuilder<ReadDbContext>()
            .UseInMemoryDatabase($"read-inbox-{Guid.NewGuid():N}")
            .ConfigureWarnings(warnings => warnings.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options);

    private static ReadInboxHandler CreateHandler(ReadDbContext db)
        => new(
            new PostgresReadRepository<IChat, InboxRowReadModel>(db),
            new PostgresReadRepository<IChat, LastReadReadModel>(db),
            new PostgresReadModelStore<IChat, LastReadReadModel>(db));

    private static InboxRowReadModel InboxRow(
        string role,
        Guid messageId,
        string product,
        long timestamp,
        string text)
        => new()
        {
            Id = DeterministicId.For("inbox", role, messageId.ToString("N")),
            Role = role,
            MessageId = messageId,
            Product = product,
            From = "@BE",
            Timestamp = timestamp,
            Version = timestamp,
            Text = text
        };
}
