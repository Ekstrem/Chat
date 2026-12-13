using Npgsql;

namespace Agents.IntegrationTests;

/// <summary>Изолированная временная БД PostgreSQL для integration-тестов.</summary>
internal sealed class PostgresTestDatabase : IAsyncDisposable
{
    private const string DefaultAdminConnection =
        "Host=localhost;Database=postgres;Username=postgres;Password=postgres";

    private readonly string _adminConnection;

    private PostgresTestDatabase(string adminConnection, string databaseName)
    {
        _adminConnection = adminConnection;
        Name = databaseName;
        ConnectionString = new NpgsqlConnectionStringBuilder(adminConnection)
        {
            Database = databaseName
        }.ConnectionString;
    }

    public string Name { get; }
    public string ConnectionString { get; }

    public static async Task<PostgresTestDatabase> CreateAsync()
    {
        var adminConnection = Environment.GetEnvironmentVariable("CHAT_TEST_POSTGRES")
                              ?? DefaultAdminConnection;
        var databaseName = $"agents_test_{Guid.NewGuid():N}";
        var database = new PostgresTestDatabase(adminConnection, databaseName);

        await using var admin = new NpgsqlDataSourceBuilder(adminConnection).Build();
        await using var connection = await admin.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE \"{databaseName}\"";
        await command.ExecuteNonQueryAsync();
        return database;
    }

    public async ValueTask DisposeAsync()
    {
        await using var admin = new NpgsqlDataSourceBuilder(_adminConnection).Build();
        await using var connection = await admin.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP DATABASE IF EXISTS \"{Name}\" WITH (FORCE)";
        await command.ExecuteNonQueryAsync();
    }
}
