using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace AmneziaGeo.Server.Routing.Dns;

internal sealed class DnsOriginIndex
{
    internal static readonly DnsOriginIndex Empty = new([]);

    private readonly IReadOnlyList<DnsOrigin> _origins;
    private readonly Prefix[] _ipv4;
    private readonly Prefix[] _ipv6;

    /// <summary>
    /// ctor
    /// </summary>
    internal DnsOriginIndex(IReadOnlyList<DnsOrigin> origins)
    {
        _origins = origins;
        _ipv4 = Build(origins, AddressFamily.InterNetwork);
        _ipv6 = Build(origins, AddressFamily.InterNetworkV6);
    }

    internal string? Find(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            return FindMapped(address);
        }

        var groups = address.AddressFamily == AddressFamily.InterNetwork ? _ipv4 : _ipv6;
        if (groups.Length == 0)
        {
            return null;
        }

        var value = Number(address);
        var found = default(string);
        foreach (var group in groups)
        {
            var key = value & group.Mask;
            if (group.Networks.TryGetValue(key, out var inbound))
            {
                if (inbound is null || (found is not null && found != inbound))
                {
                    return null;
                }

                found = inbound;
            }
        }

        return found;
    }

    private string? FindMapped(IPAddress address)
    {
        var found = default(string);
        foreach (var origin in _origins)
        {
            if (origin.Network.Contains(address))
            {
                if (found is not null && found != origin.Inbound)
                {
                    return null;
                }

                found = origin.Inbound;
            }
        }

        return found;
    }

    private static Prefix[] Build(IReadOnlyList<DnsOrigin> origins, AddressFamily family)
    {
        var groups = origins.Where(origin => origin.Network.BaseAddress.AddressFamily == family)
            .GroupBy(origin => origin.Network.PrefixLength);
        var prefixes = new List<Prefix>();
        foreach (var group in groups)
        {
            var mask = group.Key == 0 ? UInt128.Zero : UInt128.MaxValue << (128 - group.Key);
            var networks = new Dictionary<UInt128, string?>();
            foreach (var origin in group)
            {
                var value = Number(origin.Network.BaseAddress);
                if (!networks.TryAdd(value, origin.Inbound) && networks[value] != origin.Inbound)
                {
                    networks[value] = null;
                }
            }

            prefixes.Add(new Prefix(mask, networks));
        }

        return [.. prefixes];
    }

    private static UInt128 Number(IPAddress address)
    {
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out var size);
        return size == 4 ? (UInt128)BinaryPrimitives.ReadUInt32BigEndian(bytes) << 96
            : BinaryPrimitives.ReadUInt128BigEndian(bytes);
    }

    private sealed record Prefix(UInt128 Mask, Dictionary<UInt128, string?> Networks);
}
