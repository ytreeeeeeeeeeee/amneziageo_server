using System.Net;
using AmneziaGeo.Server.Awg.Device;

namespace AmneziaGeo.Server.Awg.Config;

public sealed record ConfigSubnetOverlap(string Name, string Range, string OtherName, string OtherRange);

public static class ConfigSubnets
{
    /// <summary>
    /// Finds an IPv4 conflict with another active interface.
    /// </summary>
    public static ConfigSubnetOverlap? Conflict(ServerConfig config, IEnumerable<ServerConfig> others, ServerConfig? previous = null)
    {
        if (!config.IsEnabled)
        {
            return null;
        }

        var proposed = Ipv4(config.Address);
        var added = previous is { IsEnabled: true } ? proposed.Except(Ipv4(previous.Address)) : proposed;
        var networks = added.Select(Network).Distinct().ToArray();
        if (networks.Length == 0)
        {
            return null;
        }

        foreach (var other in others.Where(one => one.Id != config.Id && one.IsEnabled))
        {
            foreach (var right in Ipv4(other.Address).Select(Network))
            {
                foreach (var left in networks)
                {
                    if (Overlaps(left, right))
                    {
                        return new(config.Name, left.ToString(), other.Name, right.ToString());
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Suggests an unallocated private /24.
    /// </summary>
    public static string? Suggest(IEnumerable<ServerConfig> endpoints)
    {
        var occupied = endpoints.SelectMany(one => Ipv4(one.Address)).Select(Network).Distinct().ToArray();
        foreach (var address in Candidates())
        {
            var candidate = Network(new AwgAllowedIp(address, 24));
            if (!occupied.Any(one => Overlaps(one, candidate)))
            {
                return new AwgAllowedIp(address, 24).ToString();
            }
        }

        return null;
    }

    private static IEnumerable<AwgAllowedIp> Ipv4(IEnumerable<string> addresses) =>
        addresses.Select(one => AwgAllowedIp.TryParse(one, out var address) && !address.IsSix ? address : null)
            .OfType<AwgAllowedIp>();

    private static IPNetwork Network(AwgAllowedIp address) => new(address.Network().Address, address.Cidr);

    private static bool Overlaps(IPNetwork left, IPNetwork right) =>
        left.Contains(right.BaseAddress) || right.Contains(left.BaseAddress);

    private static IEnumerable<IPAddress> Candidates()
    {
        for (var subnet = 0; subnet < 256; subnet++)
        {
            yield return new IPAddress([10, 8, (byte)subnet, 1]);
        }

        for (var block = 0; block < 256; block++)
        {
            if (block == 8)
            {
                continue;
            }

            for (var subnet = 0; subnet < 256; subnet++)
            {
                yield return new IPAddress([10, (byte)block, (byte)subnet, 1]);
            }
        }

        for (var block = 16; block < 32; block++)
        {
            for (var subnet = 0; subnet < 256; subnet++)
            {
                yield return new IPAddress([172, (byte)block, (byte)subnet, 1]);
            }
        }

        for (var subnet = 0; subnet < 256; subnet++)
        {
            yield return new IPAddress([192, 168, (byte)subnet, 1]);
        }
    }
}
