using System.Net.Sockets;
using AmneziaGeo.Server.Routing.Udp;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Awg.Netlink;
using AmneziaGeo.Server.Routing.Traffic;

namespace AmneziaGeo.Server.Routing.Host;

/// <summary>
/// What putting the clients of an endpoint on the host produced.
/// </summary>
/// <param name="IsDone">Whether the host took the clients.</param>
/// <param name="Message">What the host answered when it refused.</param>
public sealed record ClientSync(bool IsDone, string Message)
{
    /// <summary>
    /// The answer of a host that took the clients.
    /// </summary>
    public static readonly ClientSync Done = new(true, string.Empty);
}

/// <summary>
/// Puts the clients the panel holds on the interface of an endpoint.
/// </summary>
public sealed class ClientHost
{
    private readonly IHostNetwork _network;

    private readonly IAwgDevices _devices;

    private readonly InterfaceFile _file;

    private readonly TimeProvider _time;

    private readonly TrafficLedger? _ledger;
    private readonly UdpPorts? _udp;

    private readonly EndpointRuntime? _runtime;

    private readonly Lock _counterSync = new();

    private readonly SemaphoreSlim _operations = new(1, 1);

    /// <summary>
    /// ctor
    /// </summary>
    public ClientHost(
        IHostNetwork network,
        IAwgDevices devices,
        InterfaceFile file,
        TimeProvider? time = null,
        TrafficLedger? ledger = null, UdpPorts? udp = null, EndpointRuntime? runtime = null)
    {
        _network = network;
        _devices = devices;
        _file = file;
        _time = time ?? TimeProvider.System;
        _ledger = ledger;
        _udp = udp;
        _runtime = runtime;
    }

    public Func<ServerConfig, IReadOnlyList<TunnelClient>, CancellationToken, Task<BandwidthSync>>? PrepareLimits { get; set; }

    /// <summary>
    /// Puts the clients of an endpoint that are on and within their daily limit on its interface and into the file the
    /// host boots from.
    /// </summary>
    public async Task<ClientSync> SyncAsync(
        ServerConfig config,
        IReadOnlyList<TunnelClient> clients,
        IReadOnlyList<string> gone,
        CancellationToken ct,
        bool allowDisabled = false)
    {
        await _operations.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await SyncCoreAsync(config, clients, gone, ct, allowDisabled).ConfigureAwait(false);
        }
        finally
        {
            _operations.Release();
        }
    }

    private async Task<ClientSync> SyncCoreAsync(
        ServerConfig config,
        IReadOnlyList<TunnelClient> clients,
        IReadOnlyList<string> gone,
        CancellationToken ct,
        bool allowDisabled)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(gone);

        try
        {
            if (_runtime?.Running == false)
            {
                await _file.WriteAsync(config, Laid(clients), ct).ConfigureAwait(false);

                return ClientSync.Done;
            }

            var shaping = PrepareLimits is null ? new BandwidthSync(true, string.Empty)
                : await PrepareLimits(config, clients, ct).ConfigureAwait(false);
            var laid = Laid(clients);
            if (!_network.HasLink(config.Name))
            {
                await _file.WriteAsync(config, laid, ct).ConfigureAwait(false);
                return allowDisabled && !config.IsEnabled
                    ? ClientSync.Done : new ClientSync(false, $"the host carries no interface called '{config.Name}'");
            }

            var counterGate = _ledger?.CounterGate ?? _counterSync;
            lock (counterGate)
            {
                laid = Laid(clients);
                var away = laid.Where(client => !client.IsEnabled).Select(client => client.PublicKey).Concat(gone);
                _devices.Apply(ClientDevice.Away(config, away));
                foreach (var client in laid.Where(client => !client.IsEnabled))
                {
                    _ledger?.ForgetCounters(client.Id);
                }
                _devices.Apply(ClientDevice.Update(config, laid));
            }

            await _file.WriteAsync(config, Laid(clients), ct).ConfigureAwait(false);
            return shaping.IsDone ? ClientSync.Done : new ClientSync(false, shaping.Message);
        }
        catch (Exception ex)
            when (ex is NetlinkException or SocketException or IOException or UnauthorizedAccessException
                or InvalidOperationException)
        {
            return new ClientSync(false, ex.Message);
        }
    }

    /// <summary>
    /// Returns what the host holds for every client of an endpoint.
    /// </summary>
    public IReadOnlyList<ClientState> States(ServerConfig config, IReadOnlyList<TunnelClient> clients)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(clients);

        var peers = Peers(config);
        if (peers is null)
        {
            return [.. clients.Select(ClientState.Missing)];
        }

        var now = _time.GetUtcNow();

        return [.. clients.Select(client => ClientState.Of(client, peers.GetValueOrDefault(client.PublicKey), now))];
    }

    /// <summary>
    /// Returns the peers the interface of an endpoint carries that the panel does not hold.
    /// </summary>
    public IReadOnlyList<string> Stale(ServerConfig config, IReadOnlyList<TunnelClient> clients)
    {
        ArgumentNullException.ThrowIfNull(config);

        var peers = Peers(config);

        return peers is null ? [] : ClientDevice.Stale(peers.Keys, clients);
    }

    private TunnelClient[] Laid(IReadOnlyList<TunnelClient> clients) =>
    [
        .. clients.Select(client =>
            client.IsEnabled && _ledger?.IsSpent(client) == true ? client with { IsEnabled = false } : client)
    ];

    private Dictionary<string, AwgPeer>? Peers(ServerConfig config)
    {
        try
        {
            var device = _devices.Find(config.Name);

            return device?.Peers.Select(peer => peer.Endpoint is { } endpoint && _udp is not null
                ? peer with { Endpoint = _udp.Public(config.Name, endpoint) } : peer).ToDictionary(peer => peer.PublicKey, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is NetlinkException or IOException or InvalidOperationException)
        {
            return null;
        }
    }
}
