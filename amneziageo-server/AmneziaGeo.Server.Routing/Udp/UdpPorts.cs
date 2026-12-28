using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Routing.Host;
using System.Net;

namespace AmneziaGeo.Server.Routing.Udp;

/// <summary>
/// Maps public UDP ports to private interface listeners.
/// </summary>
public sealed class UdpPorts : IDisposable
{
    private readonly HostTurn _changes = new();
    private readonly Lock _relayLock = new();
    private readonly Dictionary<IPAddress, IPAddress> _relayAddresses = [];
    private volatile IReadOnlyDictionary<string, int> _vpn = new Dictionary<string, int>();
    private volatile IReadOnlyDictionary<int, int> _quic = new Dictionary<int, int>();
    private Func<string, IPEndPoint, IPEndPoint?>? _resolve;

    public IReadOnlyDictionary<string, int> Vpn => _vpn;

    public IReadOnlyDictionary<int, int> Quic => _quic;

    public Task<IDisposable> HoldAsync(CancellationToken ct) => _changes.HoldAsync(ct);

    public IPEndPoint Public(string name, IPEndPoint endpoint) => _resolve?.Invoke(name, endpoint) ?? endpoint;

    public void SetResolver(Func<string, IPEndPoint, IPEndPoint?>? resolve) => _resolve = resolve;

    public ServerConfig Runtime(ServerConfig config) => _vpn.TryGetValue(config.Name, out var port)
        ? config with { ListenPort = port, UdpPrivate = true } : config;

    public void Set(IReadOnlyDictionary<string, int> vpn, IReadOnlyDictionary<int, int> quic)
    {
        _vpn = vpn;
        _quic = quic;
    }

    /// <summary>
    /// Pairs a QUIC destination with its loopback relay address.
    /// </summary>
    public IPAddress? QuicRelayAddress(IPAddress destination)
    {
        lock (_relayLock)
        {
            if (_relayAddresses.TryGetValue(destination, out var address))
            {
                return address;
            }

            var index = _relayAddresses.Count + 2;
            if (index >= ushort.MaxValue)
            {
                return null;
            }

            address = new IPAddress([127, 78, (byte)(index >> 8), (byte)index]);
            _relayAddresses.Add(destination, address);
            return address;
        }
    }

    public void Dispose() => _changes.Dispose();
}
