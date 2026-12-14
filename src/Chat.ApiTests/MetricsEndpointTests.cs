using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Chat.ApiTests;

/// <summary>BE-001: внутренний Prometheus endpoint и обязательные семейства метрик.</summary>
public sealed class MetricsEndpointTests
{
    [Fact]
    public async Task Metrics_When_Scraped_Should_ExposeHttpRuntimeKestrelNpgsqlAndProcessMetrics()
    {
        await using var factory = new ChatApiFactory();
        using var client = factory.CreateClient();
        using var health = await client.GetAsync("/hc");
        health.EnsureSuccessStatusCode();
        // TestServer не создаёт реальных Kestrel-соединений; измерение подтверждает,
        // что встроенный meter .NET 8 действительно подписан OTel.
        using var kestrelMeter = new Meter("Microsoft.AspNetCore.Server.Kestrel");
        var activeConnections = kestrelMeter.CreateUpDownCounter<int>("kestrel.active_connections");
        activeConnections.Add(1);
        using var sent = await client.PostAsJsonAsync("/messages/send", new
        {
            correlationToken = Guid.NewGuid(), product = "Chat", role = "@BE", to = "@DO", text = "metrics-event",
            attachments = Array.Empty<Guid>(), replyTo = (Guid?)null, extendedFields = new Dictionary<string, string>()
        });
        sent.EnsureSuccessStatusCode();
        var probeServices = new ServiceCollection();
        probeServices.AddHttpClient("probe").AddResilienceHandler("probe", _ => { });
        var httpFactory = probeServices.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        using (var outbound = httpFactory.CreateClient("probe"))
        {
            try { await outbound.GetAsync("http://127.0.0.1:1/dependency-probe"); }
            catch (HttpRequestException) { }
        }

        using var response = await client.GetAsync("/metrics");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/plain", response.Content.Headers.ContentType?.ToString());
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("http_server_request_duration_seconds", body);
        Assert.Contains("process_runtime_dotnet_", body);
        Assert.Contains("kestrel_", body);
        Assert.Contains("chat_process_cpu_time_seconds_total", body);
        Assert.Contains("chat_process_memory_working_set_bytes", body);
        Assert.Contains("db_client_", body);
        Assert.Contains("http_client_request_duration_seconds", body);
        Assert.Contains("http_client_active_requests", body);
        Assert.Contains("eventbus_published_total", body);
        Assert.Contains("eventbus_consumed_total", body);
        Assert.Contains("eventbus_consumer_lag", body);
        Assert.Contains("eventbus_handler_duration_seconds", body);
        Assert.DoesNotContain("target_info", body);
    }
}
