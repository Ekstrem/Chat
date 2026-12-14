using Npgsql;

namespace Board.IntegrationTests;

internal sealed class BoardTestDatabase : IAsyncDisposable
{
    private readonly string _admin;
    private readonly string _name;
    private BoardTestDatabase(string admin, string name)
    {
        _admin = admin;
        _name = name;
        ConnectionString = new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString;
    }

    public string ConnectionString { get; }

    public static async Task<BoardTestDatabase> CreateAsync()
    {
        var admin = Environment.GetEnvironmentVariable("CHAT_TEST_POSTGRES")
            ?? "Host=localhost;Database=postgres;Username=postgres;Password=postgres";
        var name = "board_test_" + Guid.NewGuid().ToString("N");
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
        await command.ExecuteNonQueryAsync();
        return new BoardTestDatabase(admin, name);
    }

    public async ValueTask DisposeAsync()
    {
        await using var connection = new NpgsqlConnection(_admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)", connection);
        await command.ExecuteNonQueryAsync();
    }
}
