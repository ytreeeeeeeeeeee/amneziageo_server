using AmneziaGeo.Server.Updates;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record ReleaseItemStatus(
    string Id,
    string Kind,
    string Url,
    bool Receive,
    bool Send,
    bool Enabled,
    bool Automatic)
{
    public DateTimeOffset? LastAttempt { get; init; }
    public DateTimeOffset? LastSuccess { get; init; }
    public bool Running { get; init; }
    public bool CanCancel { get; init; }
    public bool Cancelled { get; init; }
    public FederationReleaseResult? Last { get; init; }
    public string? Error { get; init; }
    public string? Stage { get; init; }
    public string? Channel { get; init; }
}

internal sealed partial class ReleaseSyncState
{
    private sealed record Attempt(DateTimeOffset LastAttempt, DateTimeOffset? LastSuccess)
    {
        internal FederationReleaseResult? Last { get; init; }
        internal string? Error { get; init; }
        internal string? Stage { get; init; }
        internal string? Channel { get; init; }
        internal bool Cancelled { get; init; }
    }

    private readonly Dictionary<string, Attempt> _items = [];
    private readonly Dictionary<string, CancellationTokenSource> _requests = [];
    private readonly Dictionary<string, DateTimeOffset> _due = [];
    private string? _directory;

    internal void SettingsChanged(ReleaseSyncOptions before, ReleaseSyncOptions after)
    {
        foreach (var old in before.Github)
        {
            var next = after.Github.FirstOrDefault(source => source.Id == old.Id);
            if (next is null)
            {
                Forget(old.Id);
            }
            else if (old != next || before.Automatic != after.Automatic)
            {
                lock (_gate)
                {
                    _due.Remove(old.Id);
                }
            }
        }

        Invalidate();
    }

    internal void Forget(string id)
    {
        lock (_gate)
        {
            _items.Remove(id);
            _due.Remove(id);
        }
    }

    internal bool Due(string id, DateTimeOffset now)
    {
        lock (_gate)
        {
            return !_due.TryGetValue(id, out var next) || next <= now;
        }
    }

    internal ReleaseItemStatus[] Items(
        ReleaseStore? local,
        ReleaseSyncOptions options,
        ReleaseLinkedSource[] peers)
    {
        lock (_gate)
        {
            var result = new List<ReleaseItemStatus>();
            foreach (var source in options.Github)
            {
                var automatic = source.Automatic ?? options.Automatic;
                var row = new ReleaseItemStatus(source.Id, source.Kind, source.Url, true, false, source.Enabled, automatic);
                result.Add(WithHistory(row));
            }

            foreach (var peer in peers)
            {
                var key = peer.Id.ToString("N");
                var automatic = peer.Receive && options.Auto(peer.Id);
                var row = new ReleaseItemStatus(key, "linked", peer.Url, peer.Receive, peer.Send, peer.Enabled, automatic);
                result.Add(WithHistory(row));
            }

            return [.. result];
        }

        ReleaseItemStatus WithHistory(ReleaseItemStatus row)
        {
            if (_directory != local?.Directory || !_items.TryGetValue(row.Id, out var previous))
            {
                return row;
            }

            var running = _requests.TryGetValue(row.Id, out var request);
            var cancelled = previous.Cancelled || request is { IsCancellationRequested: true };
            return row with
            {
                Running = running && !cancelled,
                CanCancel = request is { IsCancellationRequested: false },
                LastAttempt = previous.LastAttempt,
                LastSuccess = previous.LastSuccess,
                Last = previous.Last,
                Error = previous.Error,
                Stage = previous.Stage,
                Channel = previous.Channel,
                Cancelled = cancelled,
            };
        }
    }

    internal void Begin(
        ReleaseStore local,
        string[] external,
        IEnumerable<string> linked,
        DateTimeOffset now,
        CancellationToken ct)
    {
        lock (_gate)
        {
            if (_directory != local.Directory)
            {
                _items.Clear();
                _due.Clear();
                _directory = local.Directory;
            }

            var next = now.AddHours(1);
            foreach (var id in external)
            {
                _due[id] = next;
            }

            foreach (var id in external.Concat(linked))
            {
                var previous = _items.GetValueOrDefault(id);
                _items[id] = new Attempt(now, previous?.LastSuccess);
                var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _requests.Add(id, request);
            }
        }
    }

    internal CancellationToken Token(string id)
    {
        lock (_gate)
        {
            return _requests[id].Token;
        }
    }

    internal void Record(
        string id,
        DateTimeOffset now,
        FederationReleaseResult? result,
        string? error,
        string? channel)
    {
        lock (_gate)
        {
            var item = _items[id];
            if (_requests[id].IsCancellationRequested)
            {
                _items[id] = item with { Cancelled = true };
                return;
            }

            var catalog = error is not null;
            error ??= result?.Error;
            if (error is null && result is { Failed: > 0 } or { Conflicts: > 0 })
            {
                error = result.Failed > 0 ? "download" : "conflict";
            }

            _items[id] = item with
            {
                Last = result,
                LastSuccess = error is null ? now : item.LastSuccess,
                Error = error,
                Stage = error is null ? null : catalog ? "catalog" : "download",
                Channel = channel,
            };
        }
    }
}
