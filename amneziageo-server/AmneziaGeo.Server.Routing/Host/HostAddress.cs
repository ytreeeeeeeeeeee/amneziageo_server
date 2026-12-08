using System.Net;
using System.Net.Sockets;

namespace AmneziaGeo.Server.Routing.Host;

/// <summary>
/// Turns the name of a server into an address.
/// </summary>
public static class HostAddress
{
    /// <summary>
    /// Returns the addresses of a host in connection order.
    /// </summary>
    public static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host.Trim('[', ']'), out var address))
        {
            return [address];
        }

        var found = await System.Net.Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        var ipv4 = found.Where(one => one.AddressFamily == AddressFamily.InterNetwork).Distinct().ToArray();
        var ipv6 = found.Where(one => one.AddressFamily == AddressFamily.InterNetworkV6).Distinct().ToArray();
        var addresses = new List<IPAddress>(ipv4.Length + ipv6.Length);
        for (var index = 0; index < Math.Max(ipv4.Length, ipv6.Length); index++)
        {
            if (index < ipv4.Length)
            {
                addresses.Add(ipv4[index]);
            }

            if (index < ipv6.Length)
            {
                addresses.Add(ipv6[index]);
            }
        }

        return addresses.Count != 0
            ? [.. addresses]
            : throw new HostNetworkException($"'{host}' does not resolve to an address");
    }

    internal static bool IsName(string host) => !IPAddress.TryParse(host.Trim('[', ']'), out _);

    internal static async Task<IPAddress[]> RefreshAsync(string host, IPAddress[] previous,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken ct)
    {
        if (!IsName(host))
        {
            return previous;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            return await resolve(host, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is SocketException or HostNetworkException or OperationCanceledException)
        {
            return previous;
        }
    }

    internal static bool HasRoute(IPEndPoint endpoint)
    {
        try
        {
            using var socket = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(endpoint);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
