using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Board.Api.Indexing;
using Board.Api.Queries;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Board.IntegrationTests;

public sealed class BoardVerdictTests
{
    private const string MessageId = "a1551e67-078a-420f-9ab1-74bbf363dbdd";

    [Fact]
    public async Task Publish_WhenVerifierChangesOnSameSha_ShouldReplaceGenerationAndBindCursor()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("DO-164"), "# DO-164 — Пилот\n**Статус:** ToDo\n");
        var artifact = await git.CommitAsync();
        await File.WriteAllTextAsync(git.CardPath("DO-164"), Card(artifact));
        await File.WriteAllTextAsync(git.CardPath("DO-165"), "# DO-165 — Без ссылки\n**Статус:** ToDo\n");
        var cardCommit = await git.CommitAsync();
        var verifier = new ResultHandler { Result = true };
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/DO-164.md", "cards/DO-165.md" }, verdictCardId: "DO-164", verifierHandler: verifier);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", BoardApiFactory.Token("Chat", "@DO"));
        await Publish(factory);
        var accepted = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards?limit=1");
        Assert.Equal(cardCommit, accepted!.Snapshot.CommitSha);
        Assert.Equal("Закрыть", Assert.Single(accepted.Items).NextAction);
        Assert.Equal("@DO", accepted.Items[0].NextRole);
        Assert.NotNull(accepted.NextCursor);
        Assert.Equal(1, verifier.Calls);
        verifier.Result = null;
        await Publish(factory);
        var unavailable = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Equal(accepted.Snapshot.Generation + 1, unavailable!.Snapshot.Generation);
        var unassigned = Assert.Single(unavailable.Items, card => card.CardId == "DO-164");
        Assert.Null(unassigned.NextRole);
        Assert.NotNull(unassigned.Diagnostic);
        using var expired = await client.GetAsync("/api/boards/Chat/cards?limit=1&cursor="
            + Uri.EscapeDataString(accepted.NextCursor!));
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        verifier.Result = true;
        await Publish(factory);
        var recovered = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/my-actions");
        Assert.Equal(unavailable.Snapshot.Generation + 1, recovered!.Snapshot.Generation);
        Assert.Equal("@DO", Assert.Single(recovered.Items).NextRole);
        await Publish(factory);
        var steady = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Equal(recovered.Snapshot.Generation, steady!.Snapshot.Generation);
        Assert.Equal(4, verifier.Calls);
    }

    [Theory]
    [InlineData("http://messages-api.chat-board-msg-dev.svc.cluster.local:8090/messages/board-verdict/verify", true)]
    [InlineData("http://messages-api.other.svc.cluster.local:8090/messages/board-verdict/verify", false)]
    [InlineData("http://messages-api.example.com:8090/messages/board-verdict/verify", false)]
    public async Task Verify_WhenHttpEndpointIsPrivateDevCluster_ShouldCallOnlyTrustedHost(string endpoint, bool permitted)
    {
        var handler = new ResultHandler { Result = true };
        using var client = new HttpClient(handler);
        var verifier = new BoardVerdictVerifier(client);
        var policy = new Board.Api.BoardVerdictOptions
        {
            Endpoint = endpoint,
            ServiceToken = BoardApiFactory.ServiceVerdictToken()
        };
        var link = new BoardVerdictLink(Guid.Parse(MessageId), new string('a', 40), "принято", "@AR", "@DO");
        var matched = await verifier.VerifyAsync("Chat", "DO-164", link, policy, CancellationToken.None);
        Assert.Equal(permitted ? true : null, matched);
        Assert.Equal(permitted ? 1 : 0, handler.Calls);
    }

    [Fact]
    public async Task Publish_WhenVerifiedReworkOrMismatch_ShouldRouteOnlyConfirmedRework()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("DO-164"), "# DO-164 — Артефакт\n**Статус:** ToDo\n");
        var artifact = await git.CommitAsync();
        await File.WriteAllTextAsync(git.CardPath("DO-164"), Card(artifact)
            .Replace("**Вердикт:** принято", "**Вердикт:** доработка", StringComparison.Ordinal));
        await git.CommitAsync();
        var verifier = new ResultHandler { Result = false };
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/DO-164.md" }, verdictCardId: "DO-164", verifierHandler: verifier);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", BoardApiFactory.Token("Chat", "@DO"));
        await Publish(factory);
        var mismatch = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Null(Assert.Single(mismatch!.Items).NextRole);
        Assert.Null(mismatch.Items[0].NextAction);
        verifier.Result = true;
        await Publish(factory);
        var confirmed = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/my-actions");
        Assert.Equal(mismatch.Snapshot.Generation + 1, confirmed!.Snapshot.Generation);
        Assert.Equal("Доработать", Assert.Single(confirmed.Items).NextAction);
        Assert.Equal("@DO", confirmed.Items[0].NextRole);
    }

    [Fact]
    public async Task Publish_WhenArtifactMissingOrLinkInvalid_ShouldNeverCallRemote()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        var nonexistent = new string('a', 40);
        await File.WriteAllTextAsync(git.CardPath("DO-164"), Card(nonexistent));
        await git.CommitAsync();
        var verifier = new ResultHandler { Result = true };
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/DO-164.md" }, verdictCardId: "DO-164", verifierHandler: verifier);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", BoardApiFactory.Token("Chat", "@DO"));
        await Publish(factory);
        var missing = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Null(Assert.Single(missing!.Items).NextRole);
        Assert.Equal(0, verifier.Calls);
        await File.WriteAllTextAsync(git.CardPath("DO-164"), Card(nonexistent).Replace("**Проверяет:** @AR", "**Проверяет:** @DO", StringComparison.Ordinal));
        await git.CommitAsync();
        await Publish(factory);
        var invalid = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Null(Assert.Single(invalid!.Items).NextRole);
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task Publish_WhenOlderVerifierResponseArrivesLate_ShouldNotResurrectRole()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("DO-164"), "# DO-164 — Артефакт\n**Статус:** ToDo\n");
        var artifact = await git.CommitAsync();
        await File.WriteAllTextAsync(git.CardPath("DO-164"), Card(artifact));
        await git.CommitAsync();
        var verifier = new BlockingResultHandler();
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/DO-164.md" }, verdictCardId: "DO-164", verifierHandler: verifier);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", BoardApiFactory.Token("Chat", "@DO"));
        using var oldScope = factory.Services.CreateScope();
        var old = oldScope.ServiceProvider.GetRequiredService<BoardPublisher>().PublishAsync("Chat", CancellationToken.None);
        try
        {
            await verifier.Started.WaitAsync(TimeSpan.FromSeconds(10));
            await Publish(factory);
            var current = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
            Assert.Null(Assert.Single(current!.Items).NextRole);
            verifier.Release();
            await old;
            var retained = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
            Assert.Equal(current.Snapshot.Generation, retained!.Snapshot.Generation);
            Assert.Null(Assert.Single(retained.Items).NextRole);
        }
        finally
        {
            verifier.Release();
            await old;
        }
    }

    [Fact]
    public async Task Publish_WhenCardHasNoVerdictLink_ShouldMakeZeroVerifierCalls()
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        await File.WriteAllTextAsync(git.CardPath("DO-164"), "# DO-164 — Артефакт\n**Статус:** ToDo\n");
        var artifact = await git.CommitAsync();
        var pending = "# DO-164 — Проверка\n**Статус:** На проверке\n**Исполнитель:** @DO\n**Проверяет:** @AR\n";
        await File.WriteAllTextAsync(git.CardPath("DO-164"), pending);
        await git.CommitAsync();
        var verifier = new ResultHandler { Result = true };
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root,
            new[] { "cards/DO-164.md" }, reviewerRoles: ["@DO"], verdictCardId: "DO-164", verifierHandler: verifier);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", BoardApiFactory.Token("Chat", "@AR"));
        await Publish(factory);
        var missing = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Null(Assert.Single(missing!.Items).NextRole);
        Assert.NotNull(missing.Items[0].Diagnostic);
        await File.WriteAllTextAsync(git.CardPath("DO-164"), pending + $"**Сдача:** {new string('a', 40)}\n");
        await git.CommitAsync();
        await Publish(factory);
        var unknown = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Null(Assert.Single(unknown!.Items).NextRole);
        Assert.NotNull(unknown.Items[0].Diagnostic);
        await File.WriteAllTextAsync(git.CardPath("DO-164"), pending + $"**Сдача:** {artifact}\n");
        await git.CommitAsync();
        await Publish(factory);
        var reviewed = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/my-actions");
        Assert.Equal("@AR", Assert.Single(reviewed!.Items).NextRole);
        await Publish(factory);
        Assert.Equal(reviewed.Snapshot.Generation, (await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards"))!.Snapshot.Generation);
        await File.WriteAllTextAsync(git.CardPath("DO-164"), (pending + $"**Сдача:** {artifact}\n")
            .Replace("**Исполнитель:** @DO", "**Исполнитель:** @AR", StringComparison.Ordinal));
        await git.CommitAsync();
        await Publish(factory);
        var selfReview = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Null(Assert.Single(selfReview!.Items).NextRole);
        Assert.NotNull(selfReview.Items[0].Diagnostic);
        await File.WriteAllTextAsync(git.CardPath("DO-164"), (pending + $"**Сдача:** {artifact}\n")
            .Replace("**Проверяет:** @AR", "**Проверяет:** @DO", StringComparison.Ordinal));
        await git.CommitAsync();
        await Publish(factory);
        var unapproved = await client.GetFromJsonAsync<BoardListDto>("/api/boards/Chat/cards");
        Assert.Null(Assert.Single(unapproved!.Items).NextRole);
        Assert.NotNull(unapproved.Items[0].Diagnostic);
        Assert.Equal(0, verifier.Calls);
    }

    [Theory]
    [InlineData("**Сдача вердикта:** 0000000000000000000000000000000000000000")]
    [InlineData("**messageId:** not-a-guid")]
    [InlineData("**Проверяет:** @DO")]
    [InlineData("**Исполнитель:** @AR")]
    public void Parse_WhenVerdictEvidenceIsInvalid_ShouldLeaveUnassigned(string replacement)
    {
        var parser = new BoardCardParser();
        var original = Card(new string('f', 40));
        var field = replacement[..replacement.IndexOf(':')];
        var line = original.Split('\n').Single(item => item.StartsWith(field + ":", StringComparison.Ordinal));
        var parsed = parser.Parse("cards/DO-164.md", original.Replace(line, replacement, StringComparison.Ordinal),
            "@LM", new[] { "@AR", "@DO", "@LM" }, Array.Empty<string>(),
            new Board.Api.BoardVerdictCardOptions { ReviewerRole = "@AR", ExecutorRole = "@DO" });
        Assert.Null(parsed.VerdictLink);
        Assert.Null(parsed.NextRole);
        Assert.NotNull(parsed.Diagnostic);
    }

    private static string Card(string sha) => $"# DO-164 — Пилот\n**Статус:** На проверке\n**Исполнитель:** @DO\n**Проверяет:** @AR\n**Сдача:** {sha}\n**Сдача вердикта:** {sha}\n**messageId:** {MessageId}\n**Вердикт:** принято\n";

    private static async Task Publish(BoardApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<BoardPublisher>().PublishAsync("Chat", CancellationToken.None);
    }

    private sealed class BlockingResultHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource<bool> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;
        public Task Started => _started.Task;
        public void Release() => _release.TrySetResult(true);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                _started.TrySetResult(true);
                await _release.Task.WaitAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { matched = true }) };
            }
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }
    }

    private sealed class ResultHandler : HttpMessageHandler
    {
        public bool? Result { get; set; }
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal("/messages/board-verdict/verify", request.RequestUri!.AbsolutePath);
            var jwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler()
                .ReadJwtToken(request.Headers.Authorization?.Parameter);
            Assert.Equal("service", jwt.Claims.Single(claim => claim.Type == "kind").Value);
            Assert.Equal("verdict-result-only", jwt.Claims.Single(claim => claim.Type == "scope").Value);
            return Task.FromResult(Result is bool matched
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { matched }) }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }
}
