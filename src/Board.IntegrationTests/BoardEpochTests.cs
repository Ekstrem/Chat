using System.Net.Http.Headers;
using System.Net.Http.Json;
using Board.Api.Indexing;
using Board.Api.Queries;
using Board.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Board.IntegrationTests;

public sealed class BoardEpochTests
{
    [Fact]
    public async Task RulesEpoch_FencesOldWorker_RejectsEqualConflict_AndAllowsExplicitRollback()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("BE-001"),
            "# BE-001 — Первая\n**Статус:** ToDo\n");
        await File.WriteAllTextAsync(git.CardPath("BE-002"),
            "# BE-002 — Вторая\n**Статус:** В работе\n**Исполнитель:** @BE\n");
        var sameSha = await git.CommitAsync();
        using var old = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-001.md" }, epoch: 1);
        using var oldClient = old.CreateClient();
        await PublishAsync(old);
        var first = await SnapshotAsync(old);
        Assert.Single(first.Items);

        using var updated = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-001.md", "cards/BE-002.md" }, epoch: 2);
        using var updatedClient = updated.CreateClient();
        await PublishAsync(updated);
        var second = await SnapshotAsync(updated);
        Assert.Equal(sameSha, second.Snapshot.CommitSha);
        Assert.NotEqual(first.Snapshot.RulesVersion, second.Snapshot.RulesVersion);
        Assert.Equal(first.Snapshot.Generation + 1, second.Snapshot.Generation);
        Assert.Equal(2, second.Items.Count);
        var state = await ReadSyncAsync(updated);
        Assert.Equal(2, state.MaxPublishedEpoch);
        await PublishAsync(old); // старый процесс начал НОВЫЙ цикл после более новой публикации
        var fenced = await ReadSyncAsync(updated);
        Assert.Equal(state.ActiveGeneration, fenced.ActiveGeneration);
        Assert.Equal(state.LastCheckedAt, fenced.LastCheckedAt);
        Assert.Equal("ok", fenced.LastAttemptResult);
        using (var oldInvalid = new BoardApiFactory(database.ConnectionString, git.Root,
                   new[] { "cards/BE-404.md" }, epoch: 1))
        {
            using var invalidClient = oldInvalid.CreateClient();
            await Assert.ThrowsAnyAsync<Exception>(() => PublishAsync(oldInvalid));
            var afterFailure = await ReadSyncAsync(oldInvalid);
            Assert.Equal(state.ActiveGeneration, afterFailure.ActiveGeneration);
            Assert.Equal(state.LastCheckedAt, afterFailure.LastCheckedAt);
            Assert.Equal("ok", afterFailure.LastAttemptResult);
        }

        using (var conflict = new BoardApiFactory(database.ConnectionString, git.Root,
                   new[] { "cards/BE-001.md" }, epoch: 2))
        {
            using var conflictClient = conflict.CreateClient();
            await Assert.ThrowsAsync<BoardRulesConflictException>(() => PublishAsync(conflict));
            var afterConflict = await ReadSyncAsync(conflict);
            Assert.Equal(state.ActiveGeneration, afterConflict.ActiveGeneration);
            Assert.Equal(state.LastCheckedAt, afterConflict.LastCheckedAt);
            Assert.Equal("ok", afterConflict.LastAttemptResult);
        }
        using var rollback = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-001.md" }, epoch: 3);
        using var rollbackClient = rollback.CreateClient();
        await PublishAsync(rollback);
        var restored = await SnapshotAsync(rollback);
        Assert.Equal(sameSha, restored.Snapshot.CommitSha);
        Assert.Equal(first.Snapshot.RulesVersion, restored.Snapshot.RulesVersion);
        Assert.Equal(second.Snapshot.Generation + 1, restored.Snapshot.Generation);
        Assert.Single(restored.Items);
        Assert.Equal(3, (await ReadSyncAsync(rollback)).MaxPublishedEpoch);
        await PublishAsync(updated); // старый epoch=2 уже не может откатить epoch=3
        Assert.Equal(restored.Snapshot.Generation, (await ReadSyncAsync(rollback)).ActiveGeneration);
    }

    private static async Task PublishAsync(BoardApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<BoardPublisher>()
            .PublishAsync("Chat", CancellationToken.None);
    }

    private static async Task<BoardListDto> SnapshotAsync(BoardApiFactory factory)
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", "@BE"));
        return (await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards"))!;
    }

    private static async Task<BoardSync> ReadSyncAsync(BoardApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<BoardDbContext>()
            .Sync.AsNoTracking().SingleAsync(row => row.Product == "Chat");
    }
}
