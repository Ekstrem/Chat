using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using AccessControl.InternalContracts;
using AccessControl.Storage;
using DigiTFactory.Libraries.CommandRepository.Postgres;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AccessControl.ApiTests;

public sealed class BoardDevAclPostgresTests
{
    private const string ExactPath = "/access/can-write?product=Chat&role=%40AR&target=%40DO%40Chat";
    private const string SigningKey = "K_ac_integration_only_2026_dedicated_signing_key_32_bytes";

    [Fact]
    public async Task IsolatedDevVerdict_RequiresLivePreciseGrantAndLeavesOrdinaryChatOpen()
    {
        await using var factory = await AccessPostgresFactory.CreateAsync();
        using var service = factory.CreateClient();
        using var lm = factory.CreateClient();
        using var ordinaryAgent = factory.CreateClient();
        service.DefaultRequestHeaders.Authorization = Bearer(Token("Chat", "@service", "service", "access-can-write-only"));
        lm.DefaultRequestHeaders.Authorization = Bearer(Token("Chat", "@LM", "agent"));
        ordinaryAgent.DefaultRequestHeaders.Authorization = Bearer(Token("Chat", "@BE", "agent"));

        Assert.False((await Verdict(service, ExactPath)).Allowed);
        Assert.True((await Verdict(ordinaryAgent,
            "/access/can-write?product=Chat&role=%40BE&target=%40DO%40Chat")).Allowed);

        // A broad product grant must not satisfy the exact target exception.
        await Grant(lm, factory, "Chat", DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeMilliseconds());
        Assert.False((await Verdict(service, ExactPath)).Allowed);

        await Grant(lm, factory, "@DO@Chat", DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeMilliseconds());
        Assert.True((await Verdict(service, ExactPath)).Allowed);

        using (var extra = await service.GetAsync(ExactPath + "&now=1"))
            Assert.Equal(HttpStatusCode.Forbidden, extra.StatusCode);

        using (var revoked = await lm.PostAsJsonAsync("/access/write/revoke", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = "@AR", target = "@DO@Chat"
        }))
            Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        await factory.WaitForProjectionAsync();
        Assert.False((await Verdict(service, ExactPath)).Allowed);

        // Real command and real verdict, with a bounded wait for the real expiry clock.
        var expiresAt = DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeMilliseconds();
        await Grant(lm, factory, "@DO@Chat", expiresAt);
        Assert.True((await Verdict(service, ExactPath)).Allowed);
        var remaining = expiresAt - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (remaining > 0) await Task.Delay(TimeSpan.FromMilliseconds(remaining + 50));
        Assert.False((await Verdict(service, ExactPath)).Allowed);
        Assert.True((await Verdict(ordinaryAgent,
            "/access/can-write?product=Chat&role=%40BE&target=%40DO%40Chat")).Allowed);
    }

    private static AuthenticationHeaderValue Bearer(string token) => new("Bearer", token);

    private static async Task<VerdictView> Verdict(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<VerdictView>())!;
    }

    private static async Task Grant(HttpClient lm, AccessPostgresFactory factory, string target, long expiresAt)
    {
        using var granted = await lm.PostAsJsonAsync("/access/write/grant", new
        {
            correlationToken = Guid.NewGuid(), subjectProduct = "Chat", subjectRole = "@AR", target, expiresAt
        });
        Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
        await factory.WaitForProjectionAsync();
    }

    private static string Token(string product, string role, string kind, string? scope = null)
    {
        var claims = new List<Claim>
        {
            new("product", product), new("role", role), new("kind", kind)
        };
        if (scope is not null) claims.Add(new Claim("scope", scope));
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey));
        var jwt = new JwtSecurityToken("chat-ac-dev", "chat-access-dev", claims,
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private sealed class AccessPostgresFactory : WebApplicationFactory<Program>, IAsyncDisposable
    {
        private readonly TemporaryAccessDatabase _database;
        private readonly Dictionary<string, string?> _previousEnvironment = new(StringComparer.Ordinal);
        private bool _started;

        private AccessPostgresFactory(TemporaryAccessDatabase database)
        {
            _database = database;
            // Minimal-host top-level Program reads builder.Configuration before test-host's
            // ConfigureAppConfiguration callback. Set process env before the host starts.
            var settings = new Dictionary<string, string>
            {
                ["ConnectionStrings__CommandDb"] = database.ConnectionString,
                ["ConnectionStrings__ReadDb"] = database.ConnectionString,
                ["AuthMode"] = "required",
                ["BypassAuth"] = "false",
                ["BoardDevAcl__Enabled"] = "true",
                ["Jwt__SigningKey"] = SigningKey,
                ["Jwt__Issuer"] = "chat-ac-dev",
                ["Jwt__Audience"] = "chat-access-dev"
            };
            foreach (var (name, value) in settings)
            {
                _previousEnvironment[name] = Environment.GetEnvironmentVariable(name);
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        public static async Task<AccessPostgresFactory> CreateAsync()
        {
            var database = await TemporaryAccessDatabase.CreateAsync();
            var factory = new AccessPostgresFactory(database);
            try
            {
                _ = factory.Services;
                factory._started = true;
                using var scope = factory.Services.CreateScope();
                var command = scope.ServiceProvider.GetRequiredService<EventStoreDbContext>();
                var read = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
                Assert.Equal(database.Name, command.Database.GetDbConnection().Database);
                Assert.Equal(database.Name, read.Database.GetDbConnection().Database);
                return factory;
            }
            catch
            {
                await factory.DisposeAsync();
                throw;
            }
        }

        public Task WaitForProjectionAsync()
            => Services.GetRequiredService<AccessEventHandler>().WaitForIdleAsync();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseContentRoot(ResolveContentRoot());
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:CommandDb"] = _database.ConnectionString,
                    ["ConnectionStrings:ReadDb"] = _database.ConnectionString,
                    ["AuthMode"] = "required",
                    ["BypassAuth"] = "false",
                    ["BoardDevAcl:Enabled"] = "true",
                    ["Jwt:SigningKey"] = SigningKey,
                    ["Jwt:Issuer"] = "chat-ac-dev",
                    ["Jwt:Audience"] = "chat-access-dev"
                }));
        }

        public new async ValueTask DisposeAsync()
        {
            try
            {
                if (_started) await WaitForProjectionAsync();
            }
            finally
            {
                try
                {
                    base.Dispose();
                    await _database.DisposeAsync();
                }
                finally
                {
                    foreach (var (name, value) in _previousEnvironment)
                        Environment.SetEnvironmentVariable(name, value);
                }
            }
        }

        private static string ResolveContentRoot()
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, "src", "AccessControl.Api");
                if (File.Exists(Path.Combine(candidate, "AccessControl.Api.csproj"))) return candidate;
                candidate = Path.Combine(directory.FullName, "AccessControl.Api");
                if (File.Exists(Path.Combine(candidate, "AccessControl.Api.csproj"))) return candidate;
            }
            throw new DirectoryNotFoundException("AccessControl.Api content root not found");
        }
    }

    private sealed class TemporaryAccessDatabase : IAsyncDisposable
    {
        private const string DefaultAdmin = "Host=localhost;Database=postgres;Username=postgres;Password=postgres";
        private readonly string _admin;
        private TemporaryAccessDatabase(string admin, string name)
        {
            _admin = admin;
            Name = name;
            ConnectionString = new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString;
        }

        public string Name { get; }
        public string ConnectionString { get; }

        public static async Task<TemporaryAccessDatabase> CreateAsync()
        {
            var admin = Environment.GetEnvironmentVariable("CHAT_TEST_POSTGRES") ?? DefaultAdmin;
            var database = new TemporaryAccessDatabase(admin, $"access_dev_test_{Guid.NewGuid():N}");
            await using var source = new NpgsqlDataSourceBuilder(admin).Build();
            await using var connection = await source.OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE DATABASE \"{database.Name}\"";
            await command.ExecuteNonQueryAsync();
            return database;
        }

        public async ValueTask DisposeAsync()
        {
            await using var source = new NpgsqlDataSourceBuilder(_admin).Build();
            await using var connection = await source.OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"DROP DATABASE IF EXISTS \"{Name}\" WITH (FORCE)";
            await command.ExecuteNonQueryAsync();
        }
    }
}
