using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace Agents.Api.Notifications;

/// <summary>R5 ADR-005: счётчик отправленных SSE-событий по event_type для /metrics.</summary>
public static class SseRegistryMetrics
{
    private static readonly ConcurrentDictionary<string, long> Sent = new(StringComparer.Ordinal);

    public static void EventSent(string eventType)
        => Sent.AddOrUpdate(eventType, 1, static (_, value) => value + 1);

    public static string Render()
    {
        var builder = new StringBuilder();
        builder.AppendLine("# HELP chat_sse_events_sent_total Отправленные SSE-события по типу");
        builder.AppendLine("# TYPE chat_sse_events_sent_total counter");
        foreach (var pair in Sent.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            builder.Append("chat_sse_events_sent_total{event_type=\"")
                .Append(pair.Key)
                .Append("\"} ")
                .AppendLine(pair.Value.ToString(CultureInfo.InvariantCulture));
        }
        return builder.ToString();
    }
}
