using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace Agents.IntegrationTests;

/// <summary>Поднимает Agents.Api на изолированной БД PostgreSQL; конфиг через env.</summary>
internal sealed class AgentsApiFactory : WebApplicationFactory<Program>
{
    private readonly PostgresTestDatabase _database;

    private AgentsApiFactory(PostgresTestDatabase database) => _database = database;

    public static async Task<AgentsApiFactory> CreateAsync()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__CommandDb", database.ConnectionString);
        Environment.SetEnvironmentVariable("ConnectionStrings__ReadDb", database.ConnectionString);
        Environment.SetEnvironmentVariable("AuthMode", "bypass");
        return new AgentsApiFactory(database);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
        => builder.UseEnvironment("Development");

    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
    }
}
