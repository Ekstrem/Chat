using System.Net.Http.Headers;
using System.Net.Http.Json;
using Board.Api;
using Board.Api.Indexing;
using Board.Api.Queries;
using Board.Api.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Board.IntegrationTests;

public sealed class BoardConcurrencyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupersededBuild_CannotOverwriteOrMarkNewSnapshotStale(bool oldBuildFails)
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("BE-001"),
            "# BE-001 — Старое\n**Статус:** ToDo\n");
        await git.CommitAsync();
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-001.md" });
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", "@BE"));
        using var oldScope = factory.Services.CreateScope();
        var delayedGit = new BlockingGitReader(oldBuildFails);
        var oldPublisher = new BoardPublisher(
            oldScope.ServiceProvider.GetRequiredService<BoardDbContext>(),
            delayedGit,
            oldScope.ServiceProvider.GetRequiredService<BoardCardParser>(),
            oldScope.ServiceProvider.GetRequiredService<IOptions<BoardOptions>>(),
            oldScope.ServiceProvider.GetRequiredService<TimeProvider>(),
            oldScope.ServiceProvider.GetRequiredService<BoardVerdictVerifier>());
        var oldTask = oldPublisher.PublishAsync("Chat", CancellationToken.None);
        try
        {
            await delayedGit.Started.WaitAsync(TimeSpan.FromSeconds(10));
            await File.WriteAllTextAsync(git.CardPath("BE-001"),
                "# BE-001 — Новое\n**Статус:** В работе\n**Исполнитель:** @BE\n");
            var latestSha = await git.CommitAsync();
            using (var currentScope = factory.Services.CreateScope())
                await currentScope.ServiceProvider.GetRequiredService<BoardPublisher>()
                    .PublishAsync("Chat", CancellationToken.None);
            delayedGit.Release();
            if (oldBuildFails)
                await Assert.ThrowsAsync<IOException>(() => oldTask);
            else
                await oldTask;
            var result = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
            Assert.NotNull(result);
            Assert.Equal(latestSha, result.Snapshot.CommitSha);
            Assert.Equal("fresh", result.Snapshot.Freshness);
            Assert.Equal(1, result.Snapshot.Generation);
            Assert.Equal("Новое", Assert.Single(result.Items).Title);
        }
        finally
        {
            delayedGit.Release();
            try { await oldTask; } catch (IOException) when (oldBuildFails) { }
        }
    }
}
