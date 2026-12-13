using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Messages.Storage;

/// <summary>Распределение durable integration events по активным SSE-подписчикам.</summary>
public sealed class IntegrationEventHub
{
    private readonly ConcurrentDictionary<Guid, Channel<IntegrationEventEntry>> _subscribers = new();

    public (Guid Id, ChannelReader<IntegrationEventEntry> Reader) Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<IntegrationEventEntry>(new BoundedChannelOptions(256)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
        _subscribers[id] = channel;
        return (id, channel.Reader);
    }

    public void Publish(IntegrationEventEntry entry)
    {
        foreach (var subscriber in _subscribers)
        {
            if (!subscriber.Value.Writer.TryWrite(entry))
            {
                // Медленный потребитель отключается и продолжает по Last-Event-ID.
                subscriber.Value.Writer.TryComplete();
            }
        }
    }

    public void Unsubscribe(Guid id)
    {
        if (_subscribers.TryRemove(id, out var channel)) channel.Writer.TryComplete();
    }
}
