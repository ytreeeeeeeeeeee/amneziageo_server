using System.Net;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Outbound;

namespace AmneziaGeo.Server.Routing.Carrier;

/// <summary>
/// Holds one websocket carrier per outbound that speaks through a wstunnel proxy.
/// </summary>
public sealed class CarrierHost : IDisposable
{
    private readonly Dictionary<string, Held> _held = new(StringComparer.Ordinal);

    private readonly Lock _sync = new();

    private readonly Action<string, Exception?>? _note;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;

    private bool _disposed;

    /// <summary>
    /// ctor
    /// </summary>
    public CarrierHost(Action<string, Exception?>? note = null, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        _note = note;
        _resolve = resolve ?? HostAddress.ResolveAsync;
    }

    /// <summary>
    /// Returns the loopback port the interface of an outbound speaks to, opening a carrier where the proxy changed.
    /// </summary>
    public async Task<int> RaiseAsync(AwgOutboundConfig outbound, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(outbound);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var link = outbound.CarrierLink;
        var proxy = WsEndpoint.Parse(link?.Url ?? outbound.Proxy, outbound.Port, outbound.Host) with { ServerName = link?.ServerName };
        if (proxy.Host.Length == 0 || (outbound.ProxyId is not null || outbound.ActiveProxy is not null) && link is null)
        {
            throw new HostNetworkException($"'{outbound.Name}' names no websocket proxy");
        }

        var target = link is null ? null : outbound.Host.Trim('[', ']');
        var mark = new Connection(proxy, outbound.Port, target, link?.Pin, outbound.PublicKey, outbound.PeerKey, outbound.CarrierToken);
        lock (_sync)
        {
            if (_held.TryGetValue(outbound.Name, out var live) && live.Mark == mark)
            {
                return live.Carrier.LocalPort;
            }
        }

        var addresses = await _resolve(proxy.Host, ct).ConfigureAwait(false);
        var stale = default(WsCarrier);
        var carrier = default(WsCarrier);
        lock (_sync)
        {
            if (_held.TryGetValue(outbound.Name, out var live))
            {
                if (live.Mark == mark)
                {
                    return live.Carrier.LocalPort;
                }

                stale = live.Carrier;
            }

            carrier = WsCarrier.Start(proxy, addresses, outbound.Port, Token(outbound), null, _note, target, link?.Pin, _resolve);
            _held[outbound.Name] = new Held(carrier, mark);
        }

        stale?.Dispose();
        _note?.Invoke($"'{outbound.Name}' carries its tunnel to {proxy.Host}:{proxy.Port} from port {carrier.LocalPort}", null);

        return carrier.LocalPort;
    }

    internal bool CanChangeAddress(string name)
    {
        lock (_sync)
        {
            return _held.TryGetValue(name, out var held) && HostAddress.IsName(held.Mark.Front.Host);
        }
    }

    internal bool TryAlternateAddress(string name)
    {
        lock (_sync)
        {
            return _held.TryGetValue(name, out var held) && held.Carrier.TryAlternateAddress();
        }
    }

    /// <summary>
    /// Takes the carrier of an outbound down.
    /// </summary>
    public void Withdraw(string name)
    {
        var carrier = default(WsCarrier);
        lock (_sync)
        {
            if (_held.Remove(name, out var held))
            {
                carrier = held.Carrier;
            }
        }

        carrier?.Dispose();
    }

    /// <summary>
    /// Returns the loopback port an outbound speaks to, zero where it carries nothing.
    /// </summary>
    public int PortOf(string name)
    {
        lock (_sync)
        {
            return _held.TryGetValue(name, out var held) ? held.Carrier.LocalPort : 0;
        }
    }

    /// <summary>
    /// Takes every carrier down.
    /// </summary>
    public void Dispose()
    {
        var carriers = default(List<WsCarrier>);
        lock (_sync)
        {
            _disposed = true;
            carriers = [.. _held.Values.Select(one => one.Carrier)];
            _held.Clear();
        }

        foreach (var carrier in carriers)
        {
            carrier.Dispose();
        }
    }

    // The header an outbound proves its keys with to the front of its server.
    private static Func<string>? Token(AwgOutboundConfig outbound)
    {
        if (outbound.ProxyId is not null || outbound.ActiveProxy is not null)
        {
            return outbound.CarrierToken.Length > 0 ? () => "Bearer " + outbound.CarrierToken : null;
        }

        return Curve25519.IsKey(outbound.PrivateKey) && Curve25519.IsKey(outbound.PeerKey)
            ? () => PeerToken.Header(outbound.PrivateKey, outbound.PeerKey, DateTimeOffset.UtcNow)
            : null;
    }

    private sealed record Connection(WsEndpoint Front, int Port, string? Target,
        string? Pin, string PublicKey, string PeerKey, string Token);

    private sealed record Held(WsCarrier Carrier, Connection Mark);
}
