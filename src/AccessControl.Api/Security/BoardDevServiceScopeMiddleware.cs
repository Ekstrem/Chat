using Chat.Shared.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace AccessControl.Api.Security;

/// <summary>Constrains the isolated Board-dev Messages→AccessControl service credential to one verdict query.</summary>
public sealed class BoardDevServiceScopeMiddleware
{
    public const string ExactGrantRequiredItem = "BoardDevAcl:RequireExactGrant";
    private readonly RequestDelegate _next;

    public BoardDevServiceScopeMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("BoardDevAcl:Enabled")
            || ChatIdentity.FromPrincipal(context.User, false)?.IsService != true)
        {
            await _next(context);
            return;
        }

        var scope = context.User.FindAll("scope").ToArray();
        var query = context.Request.Query;
        if (scope.Length != 1 || scope[0].Value != "access-can-write-only"
            || !HttpMethods.IsGet(context.Request.Method)
            || !context.Request.Path.Equals("/access/can-write", StringComparison.Ordinal)
            || query.Count != 3
            || query["product"].Count != 1 || query["product"] != "Chat"
            || query["role"].Count != 1 || query["role"] != "@AR"
            || query["target"].Count != 1 || query["target"] != "@DO@Chat")
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        // Trusted server-side marker; the query string cannot request or disable the pilot grant gate.
        context.Items[ExactGrantRequiredItem] = true;
        await _next(context);
    }
}
