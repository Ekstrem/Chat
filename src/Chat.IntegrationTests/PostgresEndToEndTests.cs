using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chat.Domain;
using Chat.InternalContracts.Views;
using Chat.Storage;
using DigiTFactory.Libraries.CommandRepository.Postgres;
using DigiTFactory.Libraries.SeedWorks.TacticalPatterns.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>QG-704/705/707: полный CEQRS-поток и Rebuild на реальном PostgreSQL.</summary>
public sealed class PostgresEndToEndTests
{
    private static readonly TimeSpan ProjectionTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Postgres_FullLifecycle_When_CommandsSent_Should_ReplayAndProjectAllState()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var marker = $"lifecycle-{Guid.NewGuid():N}";
        var attachmentId = Guid.NewGuid();

        var messageId = await SendAsync(client, marker);
        var sent = await WaitForMessageAsync(client, messageId, marker, _ => true);
        Assert.Equal("Chat", sent.Product);
        Assert.Equal(new[] { "@DO" }, sent.To.Select(item => item.Role).ToArray());

        var searchByTo = await client.GetAsync(
            $"/messages/search?to={Uri.EscapeDataString("@DO")}&text={Uri.EscapeDataString(marker)}&limit=10");
        Assert.Equal(HttpStatusCode.OK, searchByTo.StatusCode);

        var emptyAttachment = await client.PostAsJsonAsync($"/messages/{messageId}/attachments", new
        {
            correlationToken = Guid.NewGuid(),
            role = "@BE",
            attachmentId = Guid.Empty
        });
        Assert.Equal(HttpStatusCode.BadRequest, emptyAttachment.StatusCode);

        var addResponse = await client.PostAsJsonAsync($"/messages/{messageId}/attachments", new
        {
            correlationToken = Guid.NewGuid(),
            role = "@BE",
            attachmentId
        });
        Assert.Equal(HttpStatusCode.OK, addResponse.StatusCode);
        await WaitForMessageAsync(client, messageId, marker,
            view => view.Attachments.Contains(attachmentId));

        var emptyAddressee = await client.PostAsJsonAsync($"/messages/{messageId}/read", new
        {
            correlationToken = Guid.NewGuid(),
            addressee = " "
        });
        Assert.Equal(HttpStatusCode.BadRequest, emptyAddressee.StatusCode);

        var readResponse = await client.PostAsJsonAsync($"/messages/{messageId}/read", new
        {
            correlationToken = Guid.NewGuid(),
            addressee = "@DO"
        });
        Assert.Equal(HttpStatusCode.OK, readResponse.StatusCode);
        var completed = await WaitForMessageAsync(client, messageId, marker,
            view => view.ReadReceipts.Any(receipt => receipt.Role == "@DO"));

        Assert.Contains(attachmentId, completed.Attachments);
        var receipt = Assert.Single(completed.ReadReceipts);
        Assert.Equal("@DO", receipt.Role);

        using var scope = factory.Services.CreateScope();
        var eventStore = scope.ServiceProvider.GetRequiredService<EventStoreDbContext>();
        Assert.Equal(3, await eventStore.Events.CountAsync(entry => entry.Id == messageId));
        var readStore = scope.ServiceProvider.GetRequiredService<ReadDbContext>();
        var projectedProduct = await readStore.Inbox
            .Where(row => row.MessageId == messageId)
            .Select(row => row.Product)
            .SingleAsync();
        Assert.Equal("Chat", projectedProduct);
    }

    [Fact]
    public async Task Postgres_Rebuild_When_ReadStoreCleared_Should_MatchIncrementalProjection()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        var firstMarker = $"rebuild-a-{Guid.NewGuid():N}";
        var secondMarker = $"rebuild-b-{Guid.NewGuid():N}";

        var firstId = await SendAsync(client, firstMarker);
        var secondId = await SendAsync(client, secondMarker);
        await WaitForMessageAsync(client, firstId, firstMarker, _ => true);
        await WaitForMessageAsync(client, secondId, secondMarker, _ => true);

        var readResponse = await client.PostAsJsonAsync($"/messages/{firstId}/read", new
        {
            correlationToken = Guid.NewGuid(),
            addressee = "@DO"
        });
        Assert.Equal(HttpStatusCode.OK, readResponse.StatusCode);
        await WaitForMessageAsync(client, firstId, firstMarker,
            view => view.ReadReceipts.Count == 1);

        var incremental = await SnapshotAsync(factory.Services);

        using (var clearScope = factory.Services.CreateScope())
        {
            var readDb = clearScope.ServiceProvider.GetRequiredService<Chat.Storage.ReadDbContext>();
            readDb.Messages.RemoveRange(readDb.Messages);
            readDb.Inbox.RemoveRange(readDb.Inbox);
            readDb.LastRead.RemoveRange(readDb.LastRead);
            await readDb.SaveChangesAsync();
        }

        using (var rebuildScope = factory.Services.CreateScope())
        {
            var rebuild = rebuildScope.ServiceProvider.GetRequiredService<IRebuildService<IChat>>();
            await rebuild.RebuildAsync();
        }

        var rebuilt = await SnapshotAsync(factory.Services);
        Assert.Equal(incremental, rebuilt);
    }

    private static async Task<Guid> SendAsync(HttpClient client, string text)
    {
        var response = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(),
            product = "Chat",
            role = "@BE",
            to = "@DO",
            text
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return payload.RootElement.GetProperty("messageId").GetGuid();
    }

    private static async Task<MessageView> WaitForMessageAsync(
        HttpClient client,
        Guid messageId,
        string marker,
        Func<MessageView, bool> condition)
    {
        var deadline = DateTime.UtcNow + ProjectionTimeout;
        while (DateTime.UtcNow < deadline)
        {
            var views = await client.GetFromJsonAsync<List<MessageView>>(
                $"/messages/search?text={Uri.EscapeDataString(marker)}&limit=10");
            var view = views?.SingleOrDefault(item => item.Id == messageId);
            if (view is not null && condition(view))
            {
                return view;
            }

            await TestPolling.DelayAsync(100);
        }

        throw new TimeoutException($"Сообщение {messageId} не достигло ожидаемого состояния проекции.");
    }

    private static async Task<string[]> SnapshotAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Chat.Storage.ReadDbContext>();

        var messageRows = await db.Messages.AsNoTracking().OrderBy(row => row.Id).ToListAsync();
        var messages = messageRows.Select(row =>
                $"{row.Id}|{row.Version}|{row.Product}|{row.Role}|{row.Text}|" +
                $"{string.Join(',', row.To.Select(item => $"{item.Product}|{item.Role}").OrderBy(value => value))}|" +
                $"{string.Join(',', row.Attachments.OrderBy(value => value))}|" +
                $"{row.ReplyTo}|{string.Join(',', row.ExtendedFields.OrderBy(pair => pair.Key))}|" +
                $"{string.Join(',', row.ReadReceipts.Select(receipt => $"{receipt.Product}|{receipt.Role}:{receipt.Moment}"))}")
            .ToArray();
        var inbox = await db.Inbox.AsNoTracking()
            .OrderBy(row => row.Id)
            .Select(row => $"{row.Id}|{row.Role}|{row.Product}|{row.SourceProduct}|{row.MessageId}|{row.Text}|{row.ReadAt}")
            .ToArrayAsync();
        var cursors = await db.LastRead.AsNoTracking()
            .OrderBy(row => row.Id)
            .Select(row => $"{row.Id}|{row.Product}|{row.Role}|{row.LastReadAt}")
            .ToArrayAsync();

        return messages.Concat(inbox).Concat(cursors).ToArray();
    }
}
