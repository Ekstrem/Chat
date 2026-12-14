using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using Microsoft.AspNetCore.Routing;
using OpenTelemetry.Exporter.Prometheus;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace Chat.Api.Observability;

/// <summary>Единая регистрация OTel/Prometheus Chat MS (BE-001).</summary>
public static class ChatMetrics
{
    /// <summary>Регистрирует Runtime, ASP.NET Core, HttpClient, Npgsql и Kestrel метрики.</summary>
    public static IServiceCollection AddChatMetrics(this IServiceCollection services, Assembly serviceAssembly)
    {
        ArgumentNullException.ThrowIfNull(serviceAssembly);

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService("chat", serviceVersion: serviceAssembly.GetName().Version?.ToString()))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter(
                    "Npgsql",
                    "System.Net.Http",
                    "Chat.Dependencies",
                    "Microsoft.AspNetCore.Hosting",
                    "Microsoft.AspNetCore.Server.Kestrel",
                    "Chat.Process",
                    "Chat.Sse")
                .AddPrometheusExporter());

        // Process-инструментации отдельно нет: CPU/RSS собираются из Runtime процесса.
        var process = Process.GetCurrentProcess();
        var meter = new Meter("Chat.Process");
        meter.CreateObservableGauge(
            "chat_process_cpu_time_seconds_total",
            () => process.TotalProcessorTime.TotalSeconds,
            description: "Процессорное время процесса Chat MS");
        meter.CreateObservableGauge(
            "chat_process_memory_working_set_bytes",
            () => process.WorkingSet64,
            unit: "By",
            description: "Рабочий набор памяти процесса Chat MS");

        return services;
    }

    /// <summary>Внутренний scrape endpoint; публичный периметр ограничивается инфраструктурой.</summary>
    public static void MapChatMetrics(this IEndpointRouteBuilder endpoints)
        => endpoints.MapPrometheusScrapingEndpoint("/metrics").AllowAnonymous();
}
