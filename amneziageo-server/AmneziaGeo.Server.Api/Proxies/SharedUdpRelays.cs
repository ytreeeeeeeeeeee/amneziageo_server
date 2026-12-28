using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace AmneziaGeo.Server.Api.Proxies;

internal sealed class SharedUdpRelays
{
    public const int MaximumSaved = 16384;
    private static readonly TimeSpan Retention = TimeSpan.FromSeconds(30);
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<IPEndPoint, Relay> _entries = new();

    /// <summary>
    /// ctor
    /// </summary>
    public SharedUdpRelays(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    public bool Reserve(string backend, IPEndPoint endpoint, IPEndPoint client)
    {
        var relay = new Relay(backend, client, null);
        return _entries.TryAdd(endpoint, relay);
    }

    public void Retire(IPEndPoint endpoint)
    {
        if (_entries.TryGetValue(endpoint, out var entry))
        {
            var retired = entry with { Retired = _time.GetUtcNow() };
            _entries.TryUpdate(endpoint, retired, entry);
        }
    }

    public IPEndPoint? Client(IPEndPoint endpoint, string? backend = null)
    {
        if (!_entries.TryGetValue(endpoint, out var entry) || backend is not null && entry.Backend != backend)
        {
            return null;
        }

        var source = entry.Client.Address;
        var bytes = source.GetAddressBytes();
        var address = source.AddressFamily == AddressFamily.InterNetworkV6
            ? new IPAddress(bytes, source.ScopeId) : new IPAddress(bytes);
        return new IPEndPoint(address, entry.Client.Port);
    }

    public void Prune(Func<string, HashSet<IPEndPoint>?> heldRelays)
    {
        var before = _time.GetUtcNow() - Retention;
        var expired = _entries.Where(one => one.Value.Retired < before).GroupBy(one => one.Value.Backend);
        foreach (var backend in expired)
        {
            var held = heldRelays(backend.Key);
            if (held is null)
            {
                continue;
            }

            foreach (var relay in backend)
            {
                if (!held.Contains(relay.Key))
                {
                    _entries.TryRemove(relay);
                }
            }
        }
    }

    public Dictionary<string, string> Save()
    {
        var snapshot = _entries.ToArray();
        var entries = snapshot.AsEnumerable();
        if (snapshot.Length > MaximumSaved)
        {
            entries = snapshot.OrderByDescending(one => one.Value.Retired ?? DateTimeOffset.MaxValue).Take(MaximumSaved);
        }

        return entries.ToDictionary(one => one.Value.Backend + "|" + one.Key, one => one.Value.Client.ToString());
    }

    public void Restore(IReadOnlyDictionary<string, string> mappings)
    {
        var now = _time.GetUtcNow();
        foreach (var (key, value) in mappings)
        {
            var separator = key.IndexOf('|');
            if (separator <= 0 || !IPEndPoint.TryParse(key.AsSpan(separator + 1), out var relay)
                || !IPAddress.IsLoopback(relay.Address) || !IPEndPoint.TryParse(value, out var client))
            {
                continue;
            }

            var backend = key[..separator];
            var name = backend.StartsWith("vpn:", StringComparison.Ordinal) ? backend : "vpn:" + backend;
            var entry = new Relay(name, client, now);
            _entries.TryAdd(relay, entry);
        }
    }

    private sealed record Relay(string Backend, IPEndPoint Client, DateTimeOffset? Retired);
}
