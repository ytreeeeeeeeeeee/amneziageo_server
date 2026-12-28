using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Routing.Host;
using Microsoft.Extensions.Caching.Memory;

namespace AmneziaGeo.Server.Api.Status;

internal sealed class OverviewPanelAddresses(
    ListenPlan listen,
    PanelSettings settings,
    ILogger<OverviewPanelAddresses> logger) : IDisposable
{
    private readonly MemoryCache _dns = new(new MemoryCacheOptions { SizeLimit = 32 });

    internal async Task<IReadOnlyList<string>> ReadAsync(HttpContext context, CancellationToken ct)
    {
        var connection = context.Connection;
        var local = connection.LocalIpAddress is { } address ? PanelAddressSelection.Normalize(address) : null;
        var advertised = await AdvertisedAsync(context.Request.Host.Host, local, ct).ConfigureAwait(false);
        var bound = Bound(connection.LocalPort, local);

        return PanelAddressSelection.Select(advertised, bound, local);
    }

    public void Dispose()
    {
        _dns.Dispose();
    }

    private async Task<IPAddress[]> AdvertisedAsync(string host, IPAddress? local, CancellationToken ct)
    {
        var literal = IPAddress.TryParse(host.Trim('[', ']'), out var address);
        var currentDomain = !literal && IsDnsName(host)
            && (settings.Domains.Count == 0 || settings.Domains.Contains(host, StringComparer.OrdinalIgnoreCase));
        var domains = currentDomain ? [host] : settings.Domains;
        var names = domains.Where(IsDnsName)
            .Select(domain => domain.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(1));
        var resolved = await Task.WhenAll(names.Select(name => ResolveAsync(name, limit.Token, ct))).ConfigureAwait(false);
        var addresses = resolved.SelectMany(entry => entry);

        return address is null || PanelAddressSelection.Normalize(address).Equals(local)
            ? addresses.ToArray()
            : [address, .. addresses];
    }

    private static bool IsDnsName(string host) =>
        host.TrimEnd('.').Length <= PanelRules.MaxDomainLength && Uri.CheckHostName(host) == UriHostNameType.Dns;

    private async Task<IPAddress[]> ResolveAsync(string host, CancellationToken timeout, CancellationToken ct)
    {
        if (_dns.TryGetValue<IPAddress[]>(host, out var cached) && cached is not null)
        {
            return cached;
        }

        var addresses = await ResolveUncachedAsync(host, timeout, ct).ConfigureAwait(false);
        using var entry = _dns.CreateEntry(host);
        entry.SetSize(1);
        entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(addresses.Length == 0 ? 15 : 60);
        entry.Value = addresses;

        return addresses;
    }

    private async Task<IPAddress[]> ResolveUncachedAsync(string host, CancellationToken timeout, CancellationToken ct)
    {
        try
        {
            return await HostAddress.ResolveAsync(host, timeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested
            && ex is SocketException or HostNetworkException or OperationCanceledException)
        {
            logger.LogDebug(ex, "The panel name {Host} could not be resolved", host);
            return [];
        }
    }

    private List<IPAddress> Bound(int port, IPAddress? local)
    {
        var addresses = listen.Points.Where(point => point.Port == port)
            .Select(point => point.Address).ToList();
        if (local is not null)
        {
            addresses.Add(local);
        }

        var anyV6 = listen.AnyPorts.Contains(port) || addresses.Contains(IPAddress.IPv6Any);
        var anyV4 = anyV6 || addresses.Contains(IPAddress.Any);
        if (anyV4 || anyV6)
        {
            try
            {
                addresses.AddRange(LanAddresses(local).Where(ip => ip.AddressFamily == AddressFamily.InterNetwork ? anyV4 : anyV6));
            }
            catch (NetworkInformationException ex)
            {
                logger.LogDebug(ex, "The panel could not list local network addresses");
            }
        }

        return addresses;
    }

    private static IEnumerable<IPAddress> LanAddresses(IPAddress? local)
    {
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType is
                NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
            {
                continue;
            }

            var properties = adapter.GetIPProperties();
            var addresses = properties.UnicastAddresses.Select(one => PanelAddressSelection.Normalize(one.Address)).ToArray();
            if (addresses.Contains(local) || properties.GatewayAddresses.Count > 0
                || OperatingSystem.IsLinux() && Directory.Exists(Path.Combine("/sys/class/net", adapter.Name, "device")))
            {
                foreach (var address in addresses)
                {
                    yield return address;
                }
            }
        }
    }
}
