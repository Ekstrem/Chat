using System.Net;
using System.Net.Http.Json;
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
        using var sent = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to = "@DO", text = "pg-eventbus-metric",
            attachments = Array.Empty<Guid>(), replyTo = (Guid?)null, extendedFields = new Dictionary<string, string>()
        });
        sent.EnsureSuccessStatusCode();
        using var recent = await client.GetAsync("/messages/recent?since=0&limit=1");
        recent.EnsureSuccessStatusCode();

        using var response = await client.GetAsync("/metrics");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("db_client_connections_usage", body);
        Assert.Contains("db_client_connections_max", body);
        Assert.Contains("http_server_request_duration_seconds", body);
        Assert.Contains("chat_process_memory_working_set_bytes", body);
        Assert.Contains("eventbus_published_total", body);
        Assert.Contains("eventbus_consumed_total", body);
        Assert.Contains("eventbus_handler_duration_seconds", body);
    }
}
