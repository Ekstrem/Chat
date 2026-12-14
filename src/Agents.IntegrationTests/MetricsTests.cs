using Xunit;

namespace Agents.IntegrationTests;

/// <summary>P1 Grafana: /metrics отдаёт OTel-метрики с label service.</summary>
public sealed class MetricsTests
{
    [Fact]
    public async Task Metrics_When_Scraped_Should_ExposeServiceLabelAndHttpRuntimeMetrics()
    {
        await using var factory = await AgentsApiFactory.CreateAsync();
        using var client = factory.CreateClient();
        using (var health = await client.GetAsync("/hc"))
        {
            health.EnsureSuccessStatusCode();
        }

        var body = await client.GetStringAsync("/metrics");

        Assert.Contains("chat_service_info", body, StringComparison.Ordinal);
        Assert.Contains("service=\"chat-agents\"", body, StringComparison.Ordinal);
        Assert.Contains("process_runtime_dotnet_gc", body, StringComparison.Ordinal);
        Assert.Contains("process_cpu_time_seconds_total", body, StringComparison.Ordinal);
        Assert.Contains("process_memory_usage_bytes", body, StringComparison.Ordinal);
        Assert.Contains("http_server_request_duration", body, StringComparison.Ordinal);
    }
}
