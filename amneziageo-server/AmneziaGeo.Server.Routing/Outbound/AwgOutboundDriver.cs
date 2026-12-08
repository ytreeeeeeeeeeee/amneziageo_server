using System.Collections.Concurrent;
using System.Net;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Awg.Netlink;
using AmneziaGeo.Server.Routing.Carrier;
using AmneziaGeo.Server.Routing.Host;

namespace AmneziaGeo.Server.Routing.Outbound;

/// <summary>
/// Puts AmneziaWG outbounds on the host, including tunnels carried inside a websocket.
/// </summary>
public sealed class AwgOutboundDriver : IOutboundDriver
{
    private static readonly TimeSpan AddressWait = TimeSpan.FromSeconds(15);

    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
    private readonly Func<IPEndPoint, bool> _hasRoute;
    private readonly ConcurrentDictionary<string, EndpointAttempt> _attempts = new(StringComparer.Ordinal);
    private readonly IHostNetwork _network;
    private readonly IAwgDevices _devices;
    private readonly TimeProvider _time;
    private readonly CarrierHost? _carriers;

    /// <summary>
    /// ctor
    /// </summary>
    public AwgOutboundDriver(
        IHostNetwork network,
        IAwgDevices devices,
        TimeProvider? time = null,
        CarrierHost? carriers = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null,
        Func<IPEndPoint, bool>? hasRoute = null)
    {
        _network = network;
        _devices = devices;
        _time = time ?? TimeProvider.System;
        _carriers = carriers;
        _resolve = resolve ?? HostAddress.ResolveAsync;
        _hasRoute = hasRoute ?? HostAddress.HasRoute;
    }

    /// <inheritdoc/>
    public OutboundConfig Draft(string name, string kind) => AwgOutboundDefaults.Fresh(name, kind);

    /// <inheritdoc/>
    public bool Supports(string kind) => kind is OutboundKind.Wg or OutboundKind.Ws;

    /// <summary>
    /// Puts the interface, its keys, addresses and route on the host.
    /// </summary>
    public async Task ApplyAsync(OutboundConfig outbound, CancellationToken ct)
    {
        try
        {
            var awg = Settings(outbound);
            var previous = _network.HasLink(awg.Name)
                ? _devices.Find(awg.Name)?.Peers.FirstOrDefault(one => one.PublicKey == awg.PeerKey)
                : null;
            var (server, addresses) = await ServerAsync(awg, previous, ct).ConfigureAwait(false);
            var update = AwgOutboundDevice.Update(awg, server);
            var replace = Differs(outbound.Name, update.Obfuscation);
            if (replace)
            {
                await _network.RemoveLinkAsync(outbound.Name, ct).ConfigureAwait(false);
            }

            if (!_network.HasLink(outbound.Name))
            {
                await _network.AddLinkAsync(outbound.Name, ct).ConfigureAwait(false);
            }

            _devices.Apply(update with { ReplacePeers = !Holds(awg) });
            var mtu = await _network.UpAsync(awg.Name, AwgOutboundDevice.Hosts(awg.Address), awg.Mtu, ct).ConfigureAwait(false);
            await _network.RouteAsync(awg.Name, awg.Table, mtu, ct).ConfigureAwait(false);
            if (awg.UsesProxy
                ? _carriers?.CanChangeAddress(awg.Name) == true
                : addresses.Length > 1 || HostAddress.IsName(awg.Host))
            {
                var held = _attempts.GetValueOrDefault(awg.Name);
                _attempts[awg.Name] = !replace && held is not null && held.Matches(awg) && held.Server.Equals(server)
                    ? held with { Addresses = addresses }
                    : new EndpointAttempt(awg.Host, awg.Port, awg.PeerKey, server, addresses, null,
                        previous?.Endpoint?.Equals(server) == true ? null : previous?.LastHandshake,
                        previous?.RxBytes ?? 0, previous?.TxBytes ?? 0);
            }
            else
            {
                _attempts.TryRemove(awg.Name, out _);
            }
        }
        catch (NetlinkException ex)
        {
            throw new HostNetworkException(ex.Message, ex);
        }
    }

    /// <summary>
    /// Takes the carrier, route and interface off the host.
    /// </summary>
    public async Task WithdrawAsync(OutboundConfig outbound, CancellationToken ct)
    {
        _carriers?.Withdraw(outbound.Name);
        _attempts.TryRemove(outbound.Name, out _);
        await _network.ClearRouteAsync(outbound.Table, ct).ConfigureAwait(false);
        if (_network.HasLink(outbound.Name))
        {
            await _network.RemoveLinkAsync(outbound.Name, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Restores an interface the host lost or brought down, telling whether it had to.
    /// </summary>
    public async Task<bool> MendAsync(OutboundConfig outbound, CancellationToken ct)
    {
        var awg = Settings(outbound);
        // Lays a gone interface again with its keys and its carrier.
        if (!_network.HasLink(outbound.Name))
        {
            await ApplyAsync(outbound, ct).ConfigureAwait(false);

            return true;
        }

        if (!IsDown(outbound))
        {
            return await _network.RouteAsync(outbound.Name, outbound.Table, awg.Mtu, ct).ConfigureAwait(false);
        }

        var mtu = await _network.UpAsync(awg.Name, AwgOutboundDevice.Hosts(awg.Address), awg.Mtu, ct).ConfigureAwait(false);
        await _network.RouteAsync(awg.Name, awg.Table, mtu, ct).ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Reads the handshake, counters and interface state, without the shared probe verdict.
    /// </summary>
    public OutboundState State(OutboundConfig outbound)
    {
        try
        {
            var state = AwgOutboundDevice.State(Settings(outbound), _devices.Find(outbound.Name), _time.GetUtcNow());
            if (outbound.IsEnabled && !_network.HasLink(outbound.Name))
            {
                return state with { IsAlive = false, Fault = $"the interface '{outbound.Name}' is gone" };
            }

            return IsDown(outbound)
                ? state with { IsAlive = false, Fault = $"the interface '{outbound.Name}' is down" }
                : state;
        }
        catch (NetlinkException ex)
        {
            throw new HostNetworkException(ex.Message, ex);
        }
    }

    private static AwgOutboundConfig Settings(OutboundConfig outbound) =>
        outbound as AwgOutboundConfig
        ?? throw new InvalidOperationException($"the outbound '{outbound.Name}' carries no AmneziaWG settings");

    private bool IsDown(OutboundConfig outbound) =>
        _network.HasLink(outbound.Name) && !_network.IsUp(outbound.Name);

    private bool Holds(AwgOutboundConfig outbound) =>
        _devices.Find(outbound.Name)?.Peers.All(peer => peer.PublicKey == outbound.PeerKey) == true;

    // Tells whether the interface carries another obfuscation.
    private bool Differs(string name, AwgObfuscation? wanted) =>
        _network.HasLink(name) && _devices.Find(name) is { } device && !device.Obfuscation.SameAs(wanted);

    /// <summary>
    /// Tries the next address after a tunnel stops answering.
    /// </summary>
    public async Task<bool> TryAlternateAddressAsync(AwgOutboundConfig outbound, CancellationToken ct)
    {
        if (!outbound.IsEnabled
            || !_attempts.TryGetValue(outbound.Name, out var attempt) || !attempt.Matches(outbound)
            || !_network.HasLink(outbound.Name) || !_network.IsUp(outbound.Name)
            || _devices.Find(outbound.Name)?.Peers.FirstOrDefault(one => one.PublicKey == outbound.PeerKey) is not { } peer)
        {
            return false;
        }

        var now = _time.GetUtcNow();
        if (peer.RxBytes != attempt.RxBytes
            || peer.LastHandshake != attempt.PreviousHandshake && AwgOutboundDevice.Alive(peer.LastHandshake, now))
        {
            _attempts[outbound.Name] = attempt with { Since = null, RxBytes = peer.RxBytes, TxBytes = peer.TxBytes };
            return false;
        }

        if (attempt.Since is not { } since)
        {
            if (outbound.Keepalive > 0 || outbound.Probe.Length > 0 || peer.TxBytes != attempt.TxBytes)
            {
                _attempts[outbound.Name] = attempt with { Since = now };
            }

            return false;
        }

        if (now - since < AddressWait)
        {
            return false;
        }

        var server = attempt.Server;
        if (outbound.UsesProxy)
        {
            if (_carriers?.TryAlternateAddress(outbound.Name) != true)
            {
                return false;
            }
        }
        else
        {
            var addresses = await HostAddress.RefreshAsync(outbound.Host, attempt.Addresses, _resolve, ct).ConfigureAwait(false);
            attempt = attempt with { Addresses = addresses, Since = now };
            _attempts[outbound.Name] = attempt;

            var latest = _devices.Find(outbound.Name)?.Peers.FirstOrDefault(one => one.PublicKey == outbound.PeerKey);
            if (latest is null || latest.LastHandshake != peer.LastHandshake || latest.RxBytes != peer.RxBytes
                || !Equals(latest.Endpoint, peer.Endpoint))
            {
                return false;
            }

            var current = Array.IndexOf(addresses, peer.Endpoint?.Address ?? server.Address);
            var next = addresses.Skip(current + 1).Concat(addresses.Take(Math.Max(0, current)))
                .Select(address => new IPEndPoint(address, outbound.Port)).FirstOrDefault(_hasRoute);
            if (next is null)
            {
                return false;
            }

            server = next;
            _devices.Apply(new AwgUpdate
            {
                Name = outbound.Name,
                Peers = [new AwgPeerUpdate { PublicKey = outbound.PeerKey, Endpoint = server, UpdateOnly = true }],
            });
        }

        _attempts[outbound.Name] = attempt with { Server = server, Since = now, PreviousHandshake = peer.LastHandshake };
        return true;
    }

    private sealed record EndpointAttempt(string Host, int Port, string PeerKey, IPEndPoint Server, IPAddress[] Addresses,
        DateTimeOffset? Since, DateTimeOffset? PreviousHandshake, ulong RxBytes, ulong TxBytes)
    {
        public bool Matches(AwgOutboundConfig outbound) => Host == outbound.Host && Port == outbound.Port && PeerKey == outbound.PeerKey;
    }

    private async Task<(IPEndPoint Endpoint, IPAddress[] Addresses)> ServerAsync(
        AwgOutboundConfig outbound, AwgPeer? previous, CancellationToken ct)
    {
        if (!outbound.UsesProxy)
        {
            _carriers?.Withdraw(outbound.Name);
            var held = _attempts.GetValueOrDefault(outbound.Name);
            if (held is not null && held.Matches(outbound) && held.Addresses.Length > 0
                && previous?.Endpoint is { } live
                && AwgOutboundDevice.Alive(previous.LastHandshake, _time.GetUtcNow()))
            {
                return (live, held.Addresses);
            }

            var addresses = await _resolve(outbound.Host, ct).ConfigureAwait(false);
            if (previous?.Endpoint is { } endpoint && endpoint.Port == outbound.Port && addresses.Contains(endpoint.Address))
            {
                return (endpoint, addresses);
            }

            var first = addresses.Select(address => new IPEndPoint(address, outbound.Port)).FirstOrDefault(_hasRoute);
            return (first ?? new IPEndPoint(addresses[0], outbound.Port), addresses);
        }

        var carriers = _carriers
            ?? throw new HostNetworkException($"'{outbound.Name}' asks for a websocket the panel does not carry");
        var port = await carriers.RaiseAsync(outbound, ct).ConfigureAwait(false);

        return (new IPEndPoint(IPAddress.Loopback, port), []);
    }
}
