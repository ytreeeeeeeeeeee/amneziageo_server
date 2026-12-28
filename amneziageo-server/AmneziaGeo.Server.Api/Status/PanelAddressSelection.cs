using System.Net;
using System.Net.Sockets;

namespace AmneziaGeo.Server.Api.Status;

internal static class PanelAddressSelection
{
    internal static string[] Select(IEnumerable<IPAddress> advertised, IEnumerable<IPAddress> bound,
        IPAddress? connectedAddress = null)
    {
        var advertisedAddresses = Classify(advertised);
        var advertisedGlobal = Render(advertisedAddresses, Scope.Global);
        if (advertisedGlobal.Length > 0)
        {
            return advertisedGlobal;
        }

        if (advertisedAddresses.Any(entry => entry.Scope == Scope.Local && entry.Address.Equals(connectedAddress)))
        {
            return Render(advertisedAddresses, Scope.Local);
        }

        var boundAddresses = Classify(bound);
        var boundGlobal = Render(boundAddresses, Scope.Global);
        if (boundGlobal.Length > 0)
        {
            return boundGlobal;
        }

        return Render(advertisedAddresses.Concat(boundAddresses), Scope.Local);
    }

    internal static IPAddress Normalize(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4();
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0
            ? new IPAddress(address.GetAddressBytes())
            : address;
    }

    private static (IPAddress Address, Scope Scope)[] Classify(IEnumerable<IPAddress> addresses) =>
        addresses.Select(Normalize).Distinct().Select(address => (address, Classify(address))).ToArray();

    private static string[] Render(IEnumerable<(IPAddress Address, Scope Scope)> addresses, Scope scope) =>
        addresses.Where(address => address.Scope == scope)
            .Select(address => address.Address)
            .Distinct()
            .OrderBy(address => address.AddressFamily)
            .ThenBy(address => address.ToString(), StringComparer.Ordinal)
            .Select(address => address.ToString())
            .ToArray();

    private static Scope Classify(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork
            ? ClassifyIPv4(bytes)
            : ClassifyIPv6(bytes);
    }

    private static Scope ClassifyIPv4(ReadOnlySpan<byte> bytes)
    {
        var first = bytes[0];
        var second = bytes[1];
        var third = bytes[2];
        if (first == 10 ||
            first == 100 && second is >= 64 and <= 127 ||
            first == 172 && second is >= 16 and <= 31 ||
            first == 192 && second == 168)
        {
            return Scope.Local;
        }

        if (first is 0 or 127 or >= 224 ||
            first == 169 && second == 254 ||
            first == 192 && second == 0 && third is 0 or 2 ||
            first == 192 && second == 88 && third == 99 ||
            first == 198 && second is 18 or 19 ||
            first == 198 && second == 51 && third == 100 ||
            first == 203 && second == 0 && third == 113)
        {
            return Scope.Excluded;
        }

        return Scope.Global;
    }

    private static Scope ClassifyIPv6(ReadOnlySpan<byte> bytes)
    {
        if ((bytes[0] & 0xfe) == 0xfc)
        {
            return Scope.Local;
        }

        if ((bytes[0] & 0xe0) != 0x20 ||
            bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] < 2 ||
            bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8 ||
            bytes[0] == 0x20 && bytes[1] == 0x02 ||
            bytes[0] == 0x3f && bytes[1] == 0xff && (bytes[2] & 0xf0) == 0)
        {
            return Scope.Excluded;
        }

        return Scope.Global;
    }

    private enum Scope
    {
        Excluded,
        Local,
        Global
    }
}
