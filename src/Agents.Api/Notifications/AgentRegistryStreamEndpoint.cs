using System.Diagnostics.Metrics;
using System.Text.Json;
using Agents.Storage;
using Chat.Shared.Security;
using Microsoft.AspNetCore.Mvc;

namespace Agents.Api.Notifications;

/// <summary>ADR-005: SSE registry-событий BC-Agents (свой durable log).</summary>
public static class AgentRegistryStreamEndpoint
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Meter Meter = new("Chat.Sse");
    private static readonly Counter<long> EventsSent = Meter.CreateCounter<long>(
        "chat_sse_events_sent_total",
        description: "Отправленные SSE-события по типу (event_type)");

    public static void MapRegistryStream(this WebApplication app)
        => app.MapGet("/notifications/stream", StreamAsync);

    private static async Task StreamAsync(
        HttpContext context,
        [FromQuery] string? product,
        [FromServices] RegistryEventLog log,
        [FromServices] RegistryEventHub hub)
    {
        if (string.IsNullOrWhiteSpace(product))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("product: обязателен", context.RequestAborted);
            return;
        }

        var authState = context.RequestServices.GetRequiredService<ChatAuthenticationState>();
        var identity = ChatIdentity.FromPrincipal(context.User, authState.AllowAnonymous(context));
        if (identity is null || !identity.CanUseProduct(product))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var subscription = hub.Subscribe();
        var heartbeat = TimeSpan.FromMilliseconds(
            context.RequestServices.GetRequiredService<IConfiguration>().GetValue("Sse:HeartbeatMs", 15000));
        try
        {
            var replay = await log.ReplayAfterAsync(
                context.Request.Headers["Last-Event-ID"].ToString(), product, context.RequestAborted);

            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/event-stream; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache, no-store";
            context.Response.Headers.Pragma = "no-cache";

            foreach (var entry in replay)
            {
                await WriteEntryAsync(context, entry, context.RequestAborted);
            }
            await context.Response.Body.FlushAsync(context.RequestAborted);

            while (!context.RequestAborted.IsCancellationRequested)
            {
                var read = subscription.Reader.WaitToReadAsync(context.RequestAborted).AsTask();
                var delay = Task.Delay(heartbeat, context.RequestAborted);
                var completed = await Task.WhenAny(read, delay);
                if (completed == delay)
                {
                    await context.Response.WriteAsync(": heartbeat\n\n", context.RequestAborted);
                    await context.Response.Body.FlushAsync(context.RequestAborted);
                    continue;
                }

                if (!await read) break;
                if (!subscription.Reader.TryRead(out var entry)) continue;
                if (!string.Equals(entry.Payload.Product, product, StringComparison.Ordinal)) continue;
                await WriteEntryAsync(context, entry, context.RequestAborted);
            }
        }
        catch (UnknownRegistryCursorException)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                await context.Response.WriteAsync("Last-Event-ID: resync required", context.RequestAborted);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Штатный disconnect.
        }
        finally
        {
            hub.Unsubscribe(subscription.Id);
        }
    }

    private static async Task WriteEntryAsync(
        HttpContext context,
        RegistryEventEntry entry,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(entry.Payload, JsonOptions);
        EventsSent.Add(1, new KeyValuePair<string, object?>("event_type", entry.Payload.EventType));
        await context.Response.WriteAsync(
            $"id: {entry.Id}\nevent: {entry.Payload.EventType}\ndata: {payload}\n\n", cancellationToken);
        await context.Response.Body.FlushAsync(cancellationToken);
    }
}
