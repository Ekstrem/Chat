using Npgsql;

namespace Messages.IntegrationTests;

internal sealed class PostgresTestDatabase : IAsyncDisposable
{
    private const string DefaultAdminConnection =
        "Host=localhost;Database=postgres;Username=postgres;Password=postgres";

    private readonly string _adminConnection;

    private PostgresTestDatabase(string adminConnection, string name)
    {
        _adminConnection = adminConnection;
        Name = name;
        ConnectionString = new NpgsqlConnectionStringBuilder(adminConnection) { Database = name }.ConnectionString;
    }

    public string Name { get; }
    public string ConnectionString { get; }

    public static async Task<PostgresTestDatabase> CreateAsync()
    {
        var adminConnection = Environment.GetEnvironmentVariable("CHAT_TEST_POSTGRES") ?? DefaultAdminConnection;
        var name = $"messages_test_{Guid.NewGuid():N}";
        var database = new PostgresTestDatabase(adminConnection, name);
        await using var admin = new NpgsqlDataSourceBuilder(adminConnection).Build();
        await using var connection = await admin.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE \"{name}\"";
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
