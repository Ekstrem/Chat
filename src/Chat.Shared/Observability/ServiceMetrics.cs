using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Exporter.Prometheus;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace Chat.Shared.Observability;

/// <summary>Единый Prometheus/OTel scrape для микросервисов Chat (P1 Grafana).</summary>
public static class ServiceMetrics
{
    public static IServiceCollection AddServiceMetrics(this IServiceCollection services, string serviceName)
    {
        var meter = new Meter("Chat.Service");
        meter.CreateObservableGauge(
            "chat_service_info",
            () => new Measurement<int>(1,
                new KeyValuePair<string, object?>("service", serviceName),
                new KeyValuePair<string, object?>("service_name", serviceName)),
            description: "Идентификатор сервиса для Grafana (label service)");
        services.AddSingleton(meter);

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddProcessInstrumentation()
                .AddMeter(
                    "Npgsql",
                    "System.Net.Http",
                    "Microsoft.AspNetCore.Hosting",
                    "Microsoft.AspNetCore.Server.Kestrel",
                    "Chat.Sse",
                    "Chat.Service")
                .AddPrometheusExporter());
        return services;
    }

    public static void MapServiceMetrics(this IEndpointRouteBuilder endpoints)
        => endpoints.MapPrometheusScrapingEndpoint("/metrics").AllowAnonymous();
}
