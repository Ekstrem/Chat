using System.Net;
using System.Net.Http.Headers;
using Xunit;

namespace Board.IntegrationTests;

public sealed class BoardAgentAuthTests
{
    [Theory]
    [InlineData("service", "@BE")]
    [InlineData("agent", "@UNKNOWN")]
    [InlineData("other", "@BE")]
    public async Task PrivateBoardEndpoints_RejectNonAgentOrUnknownProjectRole(string kind, string role)
    {
        await using var database = await BoardTestDatabase.CreateAsync();
        await using var git = await BoardGitFixture.CreateAsync();
        using var factory = new BoardApiFactory(database.ConnectionString, git.Root, Array.Empty<string>());
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", role, kind));
        foreach (var endpoint in new[] { "/api/boards/Chat/cards", "/api/boards/Chat/my-actions" })
        {
            using var forbidden = await client.GetAsync(endpoint);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", BoardApiFactory.Token("Chat", "@BE"));
        using var knownAgent = await client.GetAsync("/api/boards/Chat/my-actions");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, knownAgent.StatusCode);
    }
}
