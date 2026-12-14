using System.Net.Http.Headers;
using System.Net.Http.Json;
using Board.Api.Indexing;
using Board.Api.Queries;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Board.IntegrationTests;

public sealed class BoardReviewerPolicyTests
{
    [Fact]
    public void ListMarkers_AreParsedForAllStructuredCardFields()
    {
        var parser = new BoardCardParser();
        var known = new[] { "@BE", "@AR", "@LM" };
        var allowedReviewers = new[] { "@AR" };
        var inWork = parser.Parse("cards/BE-001.md",
            "# BE-001 — Работа\n- **Статус:** В работе\n- **Исполнитель:** @BE\n",
            "@LM", known, allowedReviewers);
        Assert.Equal("@BE", inWork.NextRole);
        var research = parser.Parse("cards/BE-001.md",
            "# BE-001 — Проработка\n- **Статус:** На проработке\n- **Прорабатывает:** @AR\n",
            "@LM", known, allowedReviewers);
        Assert.Equal("@AR", research.NextRole);
        var pause = parser.Parse("cards/BE-001.md",
            "# BE-001 — Пауза\n- **Статус:** В паузе\n- **Пауза:** Нужно согласование\n- **Разблокирует:** @BE\n",
            "@LM", known, allowedReviewers);
        Assert.Equal("@BE", pause.NextRole);
        Assert.Equal("Нужно согласование", pause.BlockReason);
        var reviewed = parser.Parse("cards/BE-001.md",
            "# BE-001 — Проверка\n- **Статус:** На проверке\n- **Проверяет:** @AR\n",
            "@LM", known, allowedReviewers);
        Assert.Equal("@AR", reviewed.NextRole);
        var bareVerdict = parser.Parse("cards/BE-001.md",
            "# BE-001 — Проверка\n- **Статус:** На проверке\n- **Проверяет:** @AR\n- **Вердикт:** принято\n",
            "@LM", known, allowedReviewers);
        Assert.Null(bareVerdict.NextRole);
        Assert.NotNull(bareVerdict.Diagnostic);
        Assert.Throws<InvalidDataException>(() => parser.Parse("cards/BE-001.md",
            "# BE-001 — Невалидная\n- Статус: ToDo\n",
            "@LM", known, allowedReviewers));
    }

    [Fact]
    public async Task KnownRoleAloneDoesNotGrantReview_ButExplicitProjectPolicyDoes()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("BE-001"),
            "# BE-001 — Допущенный ревьюер\n- **Статус:** На проверке\n- **Проверяет:** @AR\n");
        await File.WriteAllTextAsync(git.CardPath("BE-002"),
            "# BE-002 — Недопущенный ревьюер\n- **Статус:** На проверке\n- **Проверяет:** @BE\n");
        var sha = await git.CommitAsync();
        var paths = new[] { "cards/BE-001.md", "cards/BE-002.md" };
        using (var withoutPolicy = new BoardApiFactory(database.ConnectionString, git.Root,
                   paths, epoch: 1))
        {
            using var initialization = withoutPolicy.CreateClient();
            await PublishAsync(withoutPolicy);
            using var client = AuthorizedClient(withoutPolicy, "@AR");
            var overview = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
            Assert.All(overview!.Items, card =>
            {
                Assert.Null(card.NextRole);
                Assert.NotNull(card.Diagnostic);
            });
            var actions = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/my-actions");
            Assert.Empty(actions!.Items);
        }
        using var withPolicy = new BoardApiFactory(database.ConnectionString, git.Root,
            paths, epoch: 2, reviewerRoles: new[] { "@AR" });
        using var setup = withPolicy.CreateClient();
        await PublishAsync(withPolicy);
        using var allowed = AuthorizedClient(withPolicy, "@AR");
        var allowedActions = await allowed.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/my-actions");
        Assert.Equal(sha, allowedActions!.Snapshot.CommitSha);
        Assert.Equal("BE-001", Assert.Single(allowedActions.Items).CardId);
        using var denied = AuthorizedClient(withPolicy, "@BE");
        var deniedActions = await denied.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/my-actions");
        Assert.Empty(deniedActions!.Items);
        var all = await denied.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        var unapprovedCard = Assert.Single(all!.Items, card => card.CardId == "BE-002");
        Assert.Null(unapprovedCard.NextRole);
        Assert.NotNull(unapprovedCard.Diagnostic);
    }

    private static HttpClient AuthorizedClient(BoardApiFactory factory, string role)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", role));
        return client;
    }

    private static async Task PublishAsync(BoardApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<BoardPublisher>()
            .PublishAsync("Chat", CancellationToken.None);
    }
}
