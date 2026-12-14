using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace Agents.IntegrationTests;

/// <summary>Поднимает Agents.Api на изолированной БД PostgreSQL; конфиг через env.</summary>
internal sealed class AgentsApiFactory : WebApplicationFactory<Program>
{
    internal const string TestSigningKey = "agents-grpc-dev-only-integration-key-not-for-production-2026";
    private readonly PostgresTestDatabase _database;
    private readonly bool _requiredAuth;
    private readonly bool _grpcPilot;
    private readonly bool _production;

    private AgentsApiFactory(PostgresTestDatabase database, bool requiredAuth, bool grpcPilot, bool production)
    {
        _database = database;
        _requiredAuth = requiredAuth;
        _grpcPilot = grpcPilot;
        _production = production;
    }

    public static async Task<AgentsApiFactory> CreateAsync(
        bool requiredAuth = false, bool grpcPilot = false, bool production = false)
    {
        var database = await PostgresTestDatabase.CreateAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__CommandDb", database.ConnectionString);
        Environment.SetEnvironmentVariable("ConnectionStrings__ReadDb", database.ConnectionString);
        Environment.SetEnvironmentVariable("AuthMode", requiredAuth ? "required" : "bypass");
        Environment.SetEnvironmentVariable("Jwt__SigningKey", requiredAuth ? TestSigningKey : null);
        return new AgentsApiFactory(database, requiredAuth, grpcPilot, production);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_production ? "Production" : "Development");
        builder.UseSetting("AuthMode", _requiredAuth ? "required" : "bypass");
        builder.UseSetting("Jwt:SigningKey", _requiredAuth ? TestSigningKey : string.Empty);
        builder.UseSetting("GrpcPilot:Enabled", _grpcPilot ? "true" : "false");
    }

    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
    }
}
