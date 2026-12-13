using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace AccessControl.InternalContracts.Observability;

/// <summary>Метрики существующих DTF/InMemory EventBus портов; без PII и выдуманного outbox.</summary>
public static class DependencyMetrics
{
    private static readonly Meter Meter = new("Chat.Dependencies");
    private static readonly ConcurrentDictionary<string, int> Lag = new();
    private static readonly Counter<long> Published = Meter.CreateCounter<long>("eventbus_published_total");
    private static readonly Counter<long> Consumed = Meter.CreateCounter<long>("eventbus_consumed_total");
    private static readonly Counter<long> DeadLetter = Meter.CreateCounter<long>("eventbus_dead_letter_total");
    private static readonly Histogram<double> HandlerDuration = Meter.CreateHistogram<double>("eventbus_handler_duration_seconds");

    static DependencyMetrics()
    {
        Meter.CreateObservableGauge("eventbus_consumer_lag", () => Lag.Select(pair =>
            new Measurement<int>(pair.Value, new KeyValuePair<string, object?>("consumer", pair.Key))));
    }

    public static void EventBusPublished(string eventType)
        => Published.Add(1, new KeyValuePair<string, object?>("event_type", eventType));

    public static ConsumerMeasurement StartConsumer(string eventType, string consumer)
        => new(eventType, consumer);

    public sealed class ConsumerMeasurement : IDisposable
    {
        private readonly string _eventType;
        private readonly string _consumer;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private bool _success;
        private bool _disposed;

        internal ConsumerMeasurement(string eventType, string consumer)
        {
            _eventType = eventType;
            _consumer = consumer;
            Lag.AddOrUpdate(consumer, 1, (_, value) => value + 1);
        }

        public void Success()
        {
            if (_success) return;
            _success = true;
            Consumed.Add(1,
                new KeyValuePair<string, object?>("event_type", _eventType),
                new KeyValuePair<string, object?>("consumer", _consumer));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (!_success)
            {
                DeadLetter.Add(1,
                    new KeyValuePair<string, object?>("event_type", _eventType),
                    new KeyValuePair<string, object?>("consumer", _consumer));
            }
            Lag.AddOrUpdate(_consumer, 0, (_, value) => Math.Max(0, value - 1));
            _stopwatch.Stop();
            HandlerDuration.Record(_stopwatch.Elapsed.TotalSeconds,
                new KeyValuePair<string, object?>("event_type", _eventType),
                new KeyValuePair<string, object?>("consumer", _consumer));
        }
    }
}
