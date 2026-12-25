using System.Threading.Channels;
using Integrations.Application.Connections;

namespace Integrations.Application.Banks;

/// <summary>Bank syncs asked for now (a new mapping, "sync now"), run one at a time by the background job host.</summary>
public sealed class BankSyncQueue
{
    private const int Capacity = 32;

    private readonly Channel<(Guid ConnectionId, SyncTrigger Trigger)> _channel =
        Channel.CreateBounded<(Guid, SyncTrigger)>(new BoundedChannelOptions(Capacity)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
        });

    public bool Enqueue(Guid connectionId) => _channel.Writer.TryWrite((connectionId, SyncTrigger.Manual));

    public IAsyncEnumerable<(Guid ConnectionId, SyncTrigger Trigger)> ReadAllAsync(CancellationToken ct) =>
        _channel.Reader.ReadAllAsync(ct);
}
