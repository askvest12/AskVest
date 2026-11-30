using System.Collections.Concurrent;
using System.Threading.Channels;

namespace AskVest.Modules.MarketData.Services;

/// <summary>
/// In-process fan-out of instrument ids whose latest price changed in the
/// latest poll cycle. Subscribers filter by their own symbol set; a full
/// channel drops the tick because the next poll republishes anyway.
/// </summary>
internal sealed class PriceStreamHub
{
    private readonly ConcurrentDictionary<Guid, Subscriber> _subscribers = new();

    public StreamSubscription Subscribe(IReadOnlySet<string> instrumentIds, int capacity)
    {
        var id = Guid.CreateVersion7();
        var channel = Channel.CreateBounded<StreamTick>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        _subscribers[id] = new Subscriber(instrumentIds, channel);
        return new StreamSubscription(channel.Reader, () => _subscribers.TryRemove(id, out _));
    }

    public void Publish(IReadOnlyList<string> instrumentIds)
    {
        if (instrumentIds.Count == 0)
        {
            return;
        }

        var changed = instrumentIds.ToHashSet(StringComparer.Ordinal);
        foreach (var subscriber in _subscribers.Values)
        {
            if (subscriber.InstrumentIds.Overlaps(changed))
            {
                subscriber.Channel.Writer.TryWrite(new StreamTick(instrumentIds));
            }
        }
    }

    internal int SubscriberCount => _subscribers.Count;

    private sealed record Subscriber(
        IReadOnlySet<string> InstrumentIds,
        Channel<StreamTick> Channel);

    internal sealed record StreamTick(IReadOnlyList<string> InstrumentIds);

    internal sealed class StreamSubscription(
        ChannelReader<StreamTick> reader,
        Action dispose) : IDisposable
    {
        public ChannelReader<StreamTick> Reader { get; } = reader;

        public void Dispose() => dispose();
    }
}
