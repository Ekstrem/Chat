using Chat.Storage;
using DigiTFactory.Libraries.CommandRepository.Postgres;
using Microsoft.AspNetCore.Hosting;
using WebApplicationFactory = Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Chat.IntegrationTests;

/// <summary>
/// Полный production composition root на временной PostgreSQL БД: без InMemory,
/// NullEventStoreRepository и других тестовых замен инфраструктуры.
/// </summary>
public sealed class PostgresApiFactory : WebApplicationFactory, IAsyncDisposable
{
    private readonly PostgresTestDatabase _database;
    private readonly int? _heartbeatMs;
    private readonly string? _jwtSigningKey;
    private readonly bool _bypassAuth;
    private readonly string? _authMode;

    private PostgresApiFactory(PostgresTestDatabase database, int? heartbeatMs, string? jwtSigningKey, bool bypassAuth, string? authMode)
    {
        _database = database;
        _heartbeatMs = heartbeatMs;
        _jwtSigningKey = jwtSigningKey;
        _bypassAuth = bypassAuth;
        _authMode = authMode;
    }

    public static async Task<PostgresApiFactory> CreateAsync(
        int? sseHeartbeatMs = null,
        string? jwtSigningKey = null,
        bool bypassAuth = true,
        string? authMode = null)
    {
        var database = await PostgresTestDatabase.CreateAsync();
        var factory = new PostgresApiFactory(database, sseHeartbeatMs, jwtSigningKey, bypassAuth, authMode);
        try
        {
            _ = factory.Services;
            using var scope = factory.Services.CreateScope();
            var eventStore = scope.ServiceProvider.GetRequiredService<EventStoreDbContext>();
            var readStore = scope.ServiceProvider.GetRequiredService<ReadDbContext>();
            var commandDatabase = eventStore.Database.GetDbConnection().Database;
            var readDatabase = readStore.Database.GetDbConnection().Database;
            if (commandDatabase != database.Name || readDatabase != database.Name)
            {
                throw new InvalidOperationException(
                    $"Нарушена изоляция тестовой БД: expected={database.Name}, " +
                    $"command={commandDatabase}, read={readDatabase}");
            }

            await eventStore.Database.MigrateAsync();
            await readStore.Database.MigrateAsync();
            return factory;
        }
        catch
        {
            await factory.DisposeAsync();
            throw;
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseContentRoot(ResolveApiContentRoot());
        builder.UseEnvironment("BudgetCqrs");
        builder.ConfigureLogging(logging =>
        {
            logging.ClearProviders();
            logging.AddConsole();
            logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.None);
        });
        builder.UseSetting("ConnectionStrings:CommandDb", _database.ConnectionString);
        builder.UseSetting("ConnectionStrings:ReadDb", _database.ConnectionString);
        builder.UseSetting("BypassAuth", _bypassAuth ? "true" : "false");
        if (_authMode is not null) builder.UseSetting("AuthMode", _authMode);
        if (_jwtSigningKey is not null)
        {
            builder.UseSetting("Jwt:SigningKey", _jwtSigningKey);
        }
        if (_heartbeatMs.HasValue)
        {
            builder.UseSetting("Sse:HeartbeatMs", _heartbeatMs.Value.ToString());
        }
        builder.ConfigureServices(services =>
        {
            services.Configure<Microsoft.EntityFrameworkCore.DbContextOptions>(options =>
            {
                // EF Core: не бросать ManyServiceProvidersCreatedWarning в тестах
            });
        });
    }

    public new async ValueTask DisposeAsync()
    {
        await Services.GetRequiredService<MessageEventHandler>().WaitForIdleAsync();
        base.Dispose();
        await _database.DisposeAsync();
    }

    private static string ResolveApiContentRoot()
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(typeof(PostgresApiFactory).Assembly.Location)!);
        for (var level = 0; level < 8 && directory is not null; level++, directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "Chat.Api");
            if (File.Exists(Path.Combine(candidate, "Chat.Api.csproj")))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException(
            $"Chat.Api/Chat.Api.csproj не найден при подъёме от {typeof(PostgresApiFactory).Assembly.Location}");
    }
}
