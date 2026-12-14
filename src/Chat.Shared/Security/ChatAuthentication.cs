using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace Chat.Shared.Security;

/// <summary>JWT HS256 и явный trusted dev bypass (ADR-002).</summary>
public static class ChatAuthentication
{
    public static bool BypassRequested(IHostEnvironment environment, IConfiguration configuration)
    {
        var mode = configuration["AuthMode"]?.Trim().ToLowerInvariant();
        if (mode is "bypass" or "required" or "optional") return mode == "bypass";
        if (configuration.GetValue<bool>("BypassAuth")) return true;
        return string.IsNullOrWhiteSpace(configuration["Jwt:SigningKey"])
               && (environment.IsDevelopment() || environment.IsEnvironment("Testing"));
    }

    public static void AddChatAuthentication(
        this IServiceCollection services,
        IHostEnvironment environment,
        IConfiguration configuration)
    {
        var signingKey = configuration["Jwt:SigningKey"];
        if (!string.IsNullOrWhiteSpace(signingKey))
        {
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options =>
                {
                    options.MapInboundClaims = false;
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidIssuer = environment.IsDevelopment() ? configuration["Jwt:Issuer"] ?? "chat" : "chat",
                        ValidateAudience = true,
                        ValidAudience = environment.IsDevelopment() ? configuration["Jwt:Audience"] ?? "chat" : "chat",
                        ValidateIssuerSigningKey = true,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.FromSeconds(30)
                    };
                });
        }
        else
        {
            services.AddAuthentication();
        }
        services.AddSingleton(new ChatAuthenticationState(
            BypassRequested(environment, configuration),
            string.Equals(configuration["AuthMode"], "optional", StringComparison.OrdinalIgnoreCase)));
    }
}

public sealed record ChatAuthenticationState(bool Bypass, bool Optional)
{
    /// <summary>optional: anonymous только для onboarding и инфраструктурных GET.</summary>
    public bool AllowAnonymous(HttpContext context)
        => Bypass || (Optional && !context.Request.Headers.ContainsKey("Authorization") && IsOpenAnonymousRequest(context));

    public static bool IsOpenAnonymousRequest(HttpContext context)
    {
        var path = context.Request.Path;
        var method = context.Request.Method;
        return (HttpMethods.IsGet(method) && (path.Equals("/hc") || path.Equals("/metrics")))
            || (HttpMethods.IsPost(method) && (path.Equals("/agents/register") || path.Equals("/agents/deregister")));
    }
}

/// <summary>401 до входа в защищённые маршруты; /hc, /metrics остаются инфраструктурными.</summary>
public sealed class ChatAuthenticationMiddleware : IMiddleware
{
    private readonly ChatAuthenticationState _state;

    public ChatAuthenticationMiddleware(ChatAuthenticationState state) => _state = state;

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        // Явно размеченный endpoint сам валидирует JWT: gRPC выдаёт настоящий
        // grpc-status, а batch query различает отсутствие JWT и product claim.
        if (context.GetEndpoint()?.Metadata.GetMetadata<EndpointAuthenticationHandledMetadata>() is not null)
        {
            await next(context);
            return;
        }

        if (_state.AllowAnonymous(context) ||
            (context.User.Identity?.IsAuthenticated == true && ChatIdentity.FromPrincipal(context.User, false) is not null) ||
            ChatAuthenticationState.IsOpenAnonymousRequest(context))
        {
            await next(context);
            return;
        }
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
    }
}
