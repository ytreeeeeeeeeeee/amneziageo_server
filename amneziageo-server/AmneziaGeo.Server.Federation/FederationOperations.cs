using System.Collections.Concurrent;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed class FederationOperations
{
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _active = new();

    internal IDisposable? TryHold(Guid peerId)
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return _active.TryAdd(peerId, signal) ? new Hold(_active, peerId, signal) : null;
    }

    internal async Task<IDisposable> HoldAsync(Guid peerId, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (TryHold(peerId) is { } hold)
            {
                return hold;
            }

            if (_active.TryGetValue(peerId, out var signal))
            {
                await signal.Task.WaitAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private sealed class Hold(ConcurrentDictionary<Guid, TaskCompletionSource> active, Guid peerId, TaskCompletionSource signal) : IDisposable
    {
        public void Dispose()
        {
            if (active.TryRemove(new KeyValuePair<Guid, TaskCompletionSource>(peerId, signal)))
            {
                signal.TrySetResult();
            }
        }
    }
}
