using System.Net;
using Xunit;

namespace Chat.IntegrationTests;

/// <summary>BE-001/BE-169: Npgsql-метрики на реальной PostgreSQL-конфигурации.</summary>
public sealed class MetricsPostgresTests
{
    [Fact]
    public async Task Metrics_When_RealPostgresUsed_Should_ExposeDbClientAndHttpMetrics()
    {
        await using var factory = await PostgresApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        using var recent = await client.GetAsync("/messages/recent?since=0&limit=1");
        recent.EnsureSuccessStatusCode();

        using var response = await client.GetAsync("/metrics");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("db_client_connections_usage", body);
        Assert.Contains("db_client_connections_max", body);
        Assert.Contains("http_server_request_duration_seconds", body);
        Assert.Contains("chat_process_memory_working_set_bytes", body);
    }
}
