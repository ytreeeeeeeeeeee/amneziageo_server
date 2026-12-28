using System.Globalization;
using System.Net;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Routing.Dns;

namespace AmneziaGeo.Server.Routing.Firewall;

internal sealed record TunnelAccess(string Note, string Name, string Source, string Address, int DnsPort)
{
    internal static string Mark(long id) => FormattableString.Invariant($"amneziageo vpn {id}");

    internal static IEnumerable<TunnelAccess> For(ServerConfig config, DnsSettings? resolver)
    {
        foreach (var text in config.Address)
        {
            if (AwgAllowedIp.TryParse(text, out var address) && address.Cidr > 0)
            {
                var dns = resolver is { IsEnabled: true } && (resolver.Listen.Count == 0
                    || resolver.Listen.Any(value => DnsRules.Address(value, out var ip) && ip.Equals(address.Address)));
                yield return new TunnelAccess(Mark(config.Id), config.Name, address.Network().ToString(),
                    address.Address.ToString(), dns ? resolver!.Port : 0);
            }
        }
    }

    internal bool Keeps(FirewallRule rule) => rule.Note == Note && rule.Arguments switch
    {
        ["route", "allow", "in", "on", var name, "out", "on", _, "from", var source] =>
            name == Name && SameSource(source),
        ["allow", "in", "on", var name, "from", var source, "to", var address, "port", var port, "proto", "udp" or "tcp"] =>
            name == Name && SameSource(source) && address == Address && DnsPort > 0 && port == DnsPort.ToString(CultureInfo.InvariantCulture),
        _ => false,
    };

    private bool SameSource(string value) => value == Source || (IPAddress.TryParse(value, out var ip)
        && Source == ip + (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? "/32" : "/128"));

    internal static FirewallRule? Rule(long id, TunnelFirewallCheck check)
    {
        if (!Device(check.Interface) || !AwgAllowedIp.TryParse(check.Source, out var source)
            || source.Cidr == 0 || check.Source != source.Network().ToString())
        {
            return null;
        }

        return check.Kind switch
        {
            "forward" when Device(check.Destination) => new FirewallRule(
                ["route", "allow", "in", "on", check.Interface, "out", "on", check.Destination, "from", check.Source], Mark(id)),
            "dns" when check.Protocol is "udp" or "tcp" && check.Port is > 0 and <= 65535
                && IPAddress.TryParse(check.Destination, out var ip) && ip.AddressFamily == source.Address.AddressFamily =>
                new FirewallRule(["allow", "in", "on", check.Interface, "from", check.Source, "to", check.Destination,
                    "port", check.Port.ToString(CultureInfo.InvariantCulture), "proto", check.Protocol], Mark(id)),
            _ => null,
        };
    }

    private static bool Device(string name) => name.Length is > 0 and <= 15 && name[0] != '-'
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');
}
