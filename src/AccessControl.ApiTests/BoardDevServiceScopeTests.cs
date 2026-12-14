using System.Security.Claims;
using AccessControl.Api.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AccessControl.ApiTests;

public sealed class BoardDevServiceScopeTests
{
    [Theory]
    [InlineData("/access/can-read", "Chat", "@AR", "@DO@Chat", "access-can-write-only")]
    [InlineData("/access/write/grant", "Chat", "@AR", "@DO@Chat", "access-can-write-only")]
    [InlineData("/access/can-write", "XDiary", "@AR", "@DO@Chat", "access-can-write-only")]
    [InlineData("/access/can-write", "Chat", "@BE", "@DO@Chat", "access-can-write-only")]
    [InlineData("/access/can-write", "Chat", "@AR", "@LM@Chat", "access-can-write-only")]
    [InlineData("/access/can-write", "Chat", "@AR", "@DO@Chat", "other-scope")]
    public async Task IsolatedDevServiceToken_CannotUseOtherQueriesOrGrants(
        string path, string product, string role, string target, string scope)
    {
        var (context, forwarded) = await Invoke(path, product, role, target, "service", scope);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.False(forwarded);
    }

    [Fact]
    public async Task IsolatedDevServiceToken_RejectsDuplicatedScopeOrQuery()
    {
        var (context, forwarded) = await Invoke("/access/can-write", "Chat", "@AR", "@DO@Chat",
            "service", "access-can-write-only", duplicateProduct: true);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.False(forwarded);
        Assert.False(context.Items.ContainsKey(BoardDevServiceScopeMiddleware.ExactGrantRequiredItem));
        var (extra, extraForwarded) = await Invoke("/access/can-write", "Chat", "@AR", "@DO@Chat",
            "service", "access-can-write-only", extraQuery: true);
        Assert.Equal(StatusCodes.Status403Forbidden, extra.Response.StatusCode);
        Assert.False(extraForwarded);
    }

    [Fact]
    public async Task IsolatedDevServiceToken_CanOnlyCheckTheExactAuthorizedTuple()
    {
        var (context, forwarded) = await Invoke("/access/can-write", "Chat", "@AR", "@DO@Chat",
            "service", "access-can-write-only");
        Assert.True(forwarded);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.True(context.Items.ContainsKey(BoardDevServiceScopeMiddleware.ExactGrantRequiredItem));
    }

    [Fact]
    public async Task IsolatedDevAgentIdentity_StillUsesExistingGrantAuthorization()
    {
        var (_, forwarded) = await Invoke("/access/write/grant", "Chat", "@AR", "@DO@Chat",
            "agent", null);
        Assert.True(forwarded);
    }

    private static async Task<(DefaultHttpContext Context, bool Forwarded)> Invoke(string path,
        string product, string role, string target, string kind, string? scope,
        bool duplicateProduct = false, bool extraQuery = false)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = path;
        context.Request.QueryString = extraQuery
            ? new QueryString("?product=Chat&role=%40AR&target=%40DO%40Chat&now=1")
            : duplicateProduct
            ? new QueryString("?product=Chat&product=XDiary&role=%40AR&target=%40DO%40Chat")
            : QueryString.Create(new Dictionary<string, string?>
            {
                ["product"] = product, ["role"] = role, ["target"] = target
            });
        var claims = new List<Claim>
        {
            new("kind", kind), new("product", "Chat"), new("role", "@service")
        };
        if (scope is not null) claims.Add(new Claim("scope", scope));
        context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BoardDevAcl:Enabled"] = "true"
        }).Build();
        var forwarded = false;
        var middleware = new BoardDevServiceScopeMiddleware(_ =>
        {
            forwarded = true;
            return Task.CompletedTask;
        });
        await middleware.InvokeAsync(context, config);
        return (context, forwarded);
    }
}
