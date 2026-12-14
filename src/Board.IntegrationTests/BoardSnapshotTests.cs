using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Board.Api.Indexing;
using Board.Api.Queries;
using Board.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Board.IntegrationTests;

public sealed class BoardSnapshotTests
{
    [Fact]
    public async Task PublishedSnapshot_IsAtomicAndProductScoped_WhileUnbuiltIsNotEmpty()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("BE-001"),
            "# BE-001 — Тестовая задача\n**Статус:** В работе\n**Исполнитель:** @BE\n");
        Directory.CreateDirectory(Path.Combine(git.Root, "diary"));
        await File.WriteAllTextAsync(Path.Combine(git.Root, "diary", "BE-001.md"),
            "# BE-001 — Другой проект\n**Статус:** В работе\n**Исполнитель:** @FE\n");
        var sha = await git.CommitAsync();
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-001.md" }, new[] { "diary/BE-001.md" });
        using var client = factory.CreateClient();
        using var unauthorized = await client.GetAsync("/api/boards/Chat/cards");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", "@BE"));
        using var unbuilt = await client.GetAsync("/api/boards/Chat/cards");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unbuilt.StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<BoardPublisher>().PublishAsync("Chat", CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<BoardPublisher>().PublishAsync("XDiary", CancellationToken.None);
        }
        var actions = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/my-actions");
        Assert.NotNull(actions);
        Assert.Equal(sha, actions.Snapshot.CommitSha);
        Assert.Equal("fresh", actions.Snapshot.Freshness);
        var card = Assert.Single(actions.Items);
        Assert.Equal("BE-001", card.CardId);
        Assert.Equal("@BE", card.NextRole);
        Assert.Equal("cards/BE-001.md", card.SourcePath);
        Assert.Equal(1, actions.Total);
        await PublishAsync(factory, "Chat");
        var repeated = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/my-actions");
        Assert.Equal(actions.Snapshot.Generation, repeated!.Snapshot.Generation);
        using (var scope = factory.Services.CreateScope())
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<BoardDbContext>()
                .Cards.CountAsync(row => row.Product == "Chat"));
        var single = await client.GetFromJsonAsync<BoardItemDto>("/api/boards/Chat/cards/BE-001");
        Assert.Equal(sha, single!.Snapshot.CommitSha);
        Assert.Equal("Тестовая задача", single.Item.Title);
        using var cross = await client.GetAsync("/api/boards/XDiary/cards/BE-001");
        Assert.Equal(HttpStatusCode.Forbidden, cross.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("XDiary", "@FE"));
        var diary = await client.GetFromJsonAsync<BoardListDto>("/api/boards/XDiary/my-actions");
        Assert.Equal("Другой проект", Assert.Single(diary!.Items).Title);
        Assert.DoesNotContain(diary.Items, item => item.SourcePath == "cards/BE-001.md");
        using var noCommand = await client.PostAsync("/api/boards/XDiary/cards/BE-001/close", null);
        Assert.True(noCommand.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task InvalidManifestAfterPublication_LeavesPreviousGenerationStale_ThenRetries()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("BE-001"),
            "# BE-001 — Работа\n**Статус:** На проверке\n**Проверяет:** @AR\n");
        var firstSha = await git.CommitAsync();
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-001.md" }, reviewerRoles: new[] { "@AR" });
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", "@AR"));
        await PublishAsync(factory, "Chat");
        var first = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/my-actions");
        Assert.Equal(firstSha, first!.Snapshot.CommitSha);
        Assert.Single(first.Items);
        var generation = first.Snapshot.Generation;
        await File.WriteAllTextAsync(git.CardPath("BE-001"), "# BE-001 — Работа\n**Статус:** Неверный\n");
        await git.CommitAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => PublishAsync(factory, "Chat"));
        var stale = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/my-actions");
        Assert.Equal("stale", stale!.Snapshot.Freshness);
        Assert.Equal(firstSha, stale.Snapshot.CommitSha);
        Assert.Equal(generation, stale.Snapshot.Generation);
        Assert.Single(stale.Items);
        await File.WriteAllTextAsync(git.CardPath("BE-001"),
            "# BE-001 — Работа после возврата\n**Статус:** В работе\n**Исполнитель:** @BE\n");
        var newSha = await git.CommitAsync();
        await PublishAsync(factory, "Chat");
        var recovered = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Equal(newSha, recovered!.Snapshot.CommitSha);
        Assert.Equal(generation + 1, recovered.Snapshot.Generation);
        Assert.Equal("fresh", recovered.Snapshot.Freshness);
        Assert.Equal("@BE", Assert.Single(recovered.Items).NextRole);
        var arActions = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/my-actions");
        Assert.Empty(arActions!.Items);
    }

    [Fact]
    public async Task MissingManifestPathBeforeFirstPublish_IsUnbuilt_NotEmpty()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        _ = await git.CommitAsync();
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-404.md" });
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", "@BE"));
        await Assert.ThrowsAnyAsync<Exception>(() => PublishAsync(factory, "Chat"));
        using var response = await client.GetAsync("/api/boards/Chat/cards");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var sync = await scope.ServiceProvider.GetRequiredService<BoardDbContext>().Sync.SingleAsync();
        Assert.Null(sync.ActiveGeneration);
        Assert.Equal("error", sync.LastAttemptResult);
    }

    [Fact]
    public async Task DuplicateIdsAndSymlinkAreRejected_WithoutPublishingPartialGeneration()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        var firstPath = git.CardPath("BE-001");
        await File.WriteAllTextAsync(firstPath,
            "# BE-001 — Первая\n**Статус:** ToDo\n");
        await File.WriteAllTextAsync(git.CardPath("BE-001-extra"),
            "# BE-001 — Дублированная\n**Статус:** ToDo\n");
        await git.CommitAsync();
        using (var duplicate = new BoardApiFactory(database.ConnectionString, git.Root,
                   new[] { "cards/BE-001.md", "cards/BE-001-extra.md" }))
        {
            using var duplicateClient = duplicate.CreateClient();
            await Assert.ThrowsAnyAsync<Exception>(() => PublishAsync(duplicate, "Chat"));
            using var scope = duplicate.Services.CreateScope();
            Assert.Null((await scope.ServiceProvider.GetRequiredService<BoardDbContext>()
                .Sync.SingleAsync()).ActiveGeneration);
        }

        // Подмена обычной карточки на git symlink не разрешает читать цель.
        await git.GitAsync("rm", "--", "cards/BE-001.md");
        var objectSha = (await git.GitAsync("rev-parse", "HEAD:cards/BE-001-extra.md")).Trim();
        await git.GitAsync("update-index", "--add", "--cacheinfo", $"120000,{objectSha},cards/BE-001.md");
        await git.GitAsync("-c", "user.name=Board Test", "-c", "user.email=board@example.test",
            "commit", "-m", "symlink fixture");
        using var symlink = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-001.md" });
        using var symlinkClient = symlink.CreateClient();
        await Assert.ThrowsAnyAsync<Exception>(() => PublishAsync(symlink, "Chat"));
        using (var scope = symlink.Services.CreateScope())
            Assert.Null((await scope.ServiceProvider.GetRequiredService<BoardDbContext>()
                .Sync.SingleAsync()).ActiveGeneration);
    }

    [Fact]
    public async Task CursorIsBoundToGeneration_AndRejectsCrossProductAndTampering()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("BE-001"),
            "# BE-001 — Первая\n**Статус:** ToDo\n");
        await File.WriteAllTextAsync(git.CardPath("BE-002"),
            "# BE-002 — Вторая\n**Статус:** ToDo\n");
        await git.CommitAsync();
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/BE-001.md", "cards/BE-002.md" });
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", "@BE"));
        await PublishAsync(factory, "Chat");
        var first = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards?limit=1");
        Assert.NotNull(first);
        Assert.Equal(2, first.Total);
        Assert.Equal("BE-001", Assert.Single(first.Items).CardId);
        Assert.NotNull(first.NextCursor);
        var cursor = Uri.EscapeDataString(first.NextCursor);
        var next = await client.GetFromJsonAsync<BoardListDto>(
            "/api/boards/Chat/cards?limit=1&cursor=" + cursor);
        Assert.Equal("BE-002", Assert.Single(next!.Items).CardId);
        using var wrongSubject = await client.GetAsync(
            "/api/boards/Chat/my-actions?cursor=" + cursor);
        Assert.Equal(HttpStatusCode.BadRequest, wrongSubject.StatusCode);
        using var tampered = await client.GetAsync(
            "/api/boards/Chat/cards?cursor=" + cursor + "x");
        Assert.Equal(HttpStatusCode.BadRequest, tampered.StatusCode);
        await File.WriteAllTextAsync(git.CardPath("BE-002"),
            "# BE-002 — Изменена\n**Статус:** ToDo\n");
        await git.CommitAsync();
        await PublishAsync(factory, "Chat");
        using var changed = await client.GetAsync(
            "/api/boards/Chat/cards?cursor=" + cursor);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
    }

    [Fact]
    public void RoleOutsideTrustedProjectRegistry_DoesNotBecomePersonalAction()
    {
        var parser = new BoardCardParser();
        var unknown = parser.Parse("cards/BE-001.md",
            "# BE-001 — Работа\n**Статус:** В работе\n**Исполнитель:** @UNKNOWN\n",
            "@LM", new[] { "@BE", "@LM" }, Array.Empty<string>());
        Assert.Null(unknown.NextRole);
        Assert.NotNull(unknown.Diagnostic);
        var known = parser.Parse("cards/BE-001.md",
            "# BE-001 — Работа\n**Статус:** В работе\n**Исполнитель:** @BE\n",
            "@LM", new[] { "@BE", "@LM" }, Array.Empty<string>());
        Assert.Equal("@BE", known.NextRole);
    }

    [Theory]
    [InlineData("Статус: ToDo")]
    [InlineData("**Статус**: ToDo")]
    public void NonCanonicalStatus_IsRejectedRatherThanMisreportedAsValid(string status)
    {
        var parser = new BoardCardParser();
        Assert.Throws<InvalidDataException>(() => parser.Parse("cards/BE-005.md",
            $"# BE-005 — Legacy карточка\n{status}\n", "@LM", new[] { "@LM" }, Array.Empty<string>()));
    }

    [Theory]
    [InlineData("принято")]
    [InlineData("доработка")]
    public void BareVerdict_CannotAssignEitherReviewerDecisionToCurrentDelivery(string verdict)
    {
        var parser = new BoardCardParser();
        var card = parser.Parse("cards/BE-001.md",
            $"# BE-001 — Поставка\\n**Статус:** На проверке\\n**Исполнитель:** @BE\\n**Проверяет:** @AR\\n**Вердикт:** {verdict}\\n"
                .Replace("\\n", "\n", StringComparison.Ordinal), "@LM",
                new[] { "@AR", "@BE", "@LM" }, new[] { "@AR" });
        Assert.Null(card.NextRole);
        Assert.NotNull(card.Diagnostic);
    }

    [Fact]
    public async Task EmptyPublishedSnapshot_DiffersFromUnbuilt_AndManifestChangeRebuildsSameSha()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("BE-001"),
            "# BE-001 — Только одна карточка\n**Статус:** ToDo\n");
        var sha = await git.CommitAsync();
        long generation;
        string rules;
        using (var first = new BoardApiFactory(database.ConnectionString, git.Root,
                   new[] { "cards/BE-001.md" }))
        {
            using var client = first.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer", BoardApiFactory.Token("Chat", "@BE"));
            await PublishAsync(first, "Chat");
            var listed = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
            Assert.Single(listed!.Items);
            generation = listed.Snapshot.Generation;
            rules = listed.Snapshot.RulesVersion;
        }
        using var second = new BoardApiFactory(database.ConnectionString, git.Root,
            Array.Empty<string>(), epoch: 2);
        using var emptyClient = second.CreateClient();
        emptyClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", "@BE"));
        await PublishAsync(second, "Chat");
        var empty = await emptyClient.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.NotNull(empty);
        Assert.Equal(sha, empty.Snapshot.CommitSha);
        Assert.NotEqual(rules, empty.Snapshot.RulesVersion);
        Assert.Equal(generation + 1, empty.Snapshot.Generation);
        Assert.Equal("fresh", empty.Snapshot.Freshness);
        Assert.Empty(empty.Items);
        Assert.Equal(0, empty.Total);
    }

    private static async Task PublishAsync(BoardApiFactory factory, string product)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<BoardPublisher>().PublishAsync(product, CancellationToken.None);
    }
}
