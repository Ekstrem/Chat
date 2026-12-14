using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Agents.Storage;

/// <summary>Распределение registry-событий по активным SSE-подписчикам Agents.</summary>
public sealed class RegistryEventHub
{
    private readonly ConcurrentDictionary<Guid, Channel<RegistryEventEntry>> _subscribers = new();

    public (Guid Id, ChannelReader<RegistryEventEntry> Reader) Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<RegistryEventEntry>(new BoundedChannelOptions(256)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });
        _subscribers[id] = channel;
        return (id, channel.Reader);
    }

    public void Publish(RegistryEventEntry entry)
    {
        foreach (var subscriber in _subscribers)
        {
            if (!subscriber.Value.Writer.TryWrite(entry))
            {
                subscriber.Value.Writer.TryComplete();
            }
        }
    }

    public void Unsubscribe(Guid id)
    {
        if (_subscribers.TryRemove(id, out var channel)) channel.Writer.TryComplete();
    }
}
