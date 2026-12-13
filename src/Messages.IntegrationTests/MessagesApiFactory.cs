using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace Messages.IntegrationTests;

internal sealed class MessagesApiFactory : WebApplicationFactory<Program>
{
    private readonly PostgresTestDatabase _database;

    private MessagesApiFactory(PostgresTestDatabase database) => _database = database;

    public static async Task<MessagesApiFactory> CreateAsync()
    {
        var database = await PostgresTestDatabase.CreateAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__CommandDb", database.ConnectionString);
        Environment.SetEnvironmentVariable("ConnectionStrings__ReadDb", database.ConnectionString);
        Environment.SetEnvironmentVariable("AuthMode", "bypass");
        return new MessagesApiFactory(database);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
        => builder.UseEnvironment("Development");

    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
    }
}
