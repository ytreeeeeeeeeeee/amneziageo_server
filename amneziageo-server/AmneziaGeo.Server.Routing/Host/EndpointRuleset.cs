using System.Globalization;
using System.Text;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;

namespace AmneziaGeo.Server.Routing.Host;

/// <summary>
/// Writes the firewall ruleset that carries what the clients of the endpoints send and what reaches them back.
/// </summary>
public static class EndpointRuleset
{
    /// <summary>
    /// The firewall table the endpoint rules live in.
    /// </summary>
    public const string TableName = "amneziageo_in";

    /// <summary>
    /// Returns the ruleset that masquerades the clients, holds them out of the closed ranges and lets through what the
    /// clients take from the tunnel.
    /// </summary>
    public static string Text(
        IReadOnlyList<ServerConfig> configs,
        IReadOnlyList<TunnelClient> clients,
        string uplink)
    {
        ArgumentNullException.ThrowIfNull(configs);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(uplink);

        var live = configs.Where(config => config.IsEnabled).ToArray();
        var taken = clients.Where(client => client.IsEnabled).ToArray();
        var text = new StringBuilder();
        text.Append("table inet ").Append(TableName).Append('\n');
        text.Append("delete table inet ").Append(TableName).Append('\n');
        text.Append("table inet ").Append(TableName).Append(" {\n");
        foreach (var config in live)
        {
            Sets(text, config, Open(taken, config));
        }

        var access = taken.Select(client => (Client: client, Config: live.FirstOrDefault(config => config.Id == client.ConfigId)))
            .Where(one => one.Config is not null)
            .Select(one => (one.Client, Config: one.Config!, Policy: InboundAccessPolicy.Taken(one.Client, one.Config!)))
            .Where(one => one.Policy is not null).ToArray();
        foreach (var one in access)
        {
            SourceSets(text, one.Client, one.Policy!, live, taken);
        }

        Postrouting(text, live, uplink);
        Forward(text, live, access);
        Output(text, access);
        text.Append("}\n");

        return text.ToString();
    }

    private static void Sets(StringBuilder text, ServerConfig config, IReadOnlyList<AwgAllowedIp> open)
    {
        Set(text, Set4(config.Id), "ipv4_addr", open.Where(range => !range.IsSix));
        Set(text, Set6(config.Id), "ipv6_addr", open.Where(range => range.IsSix));
    }

    private static void Set(StringBuilder text, string name, string type, IEnumerable<AwgAllowedIp> ranges)
    {
        var items = ranges.Select(range => range.ToString()).Distinct(StringComparer.Ordinal).ToArray();
        text.Append("\tset ").Append(name).Append(" {\n");
        text.Append("\t\ttype ").Append(type).Append('\n');
        text.Append("\t\tflags interval\n");
        if (items.Length > 0)
        {
            text.Append("\t\telements = { ").Append(string.Join(", ", items)).Append(" }\n");
        }

        text.Append("\t}\n\n");
    }

    private static void Postrouting(
        StringBuilder text,
        IReadOnlyList<ServerConfig> configs,
        string uplink)
    {
        text.Append("\tchain postrouting {\n");
        text.Append("\t\ttype nat hook postrouting priority srcnat; policy accept;\n");
        foreach (var config in configs.Where(one => one.Nat && uplink.Length > 0))
        {
            foreach (var range in Networks(config.Address))
            {
                text.Append("\t\t").Append(Family(range)).Append(" saddr ").Append(range)
                    .Append(" oifname \"").Append(uplink).Append("\" masquerade\n");
            }
        }

        text.Append("\t}\n\n");
    }

    private static void Forward(StringBuilder text, IReadOnlyList<ServerConfig> configs,
        IReadOnlyList<(TunnelClient Client, ServerConfig Config, InboundAccessPolicy? Policy)> access)
    {
        text.Append("\tchain forward {\n");
        text.Append("\t\ttype filter hook forward priority filter; policy accept;\n");
        text.Append("\t\tct state established,related accept\n");
        foreach (var one in access)
        {
            foreach (var range in Points(one.Client.Address))
            {
                var family = Family(range);
                text.Append("\t\toifname \"").Append(one.Config.Name).Append("\" ").Append(family)
                    .Append(" daddr ").Append(range).Append(" iifname . ").Append(family)
                    .Append(" saddr @").Append(SourceSet(one.Client.Id, range.IsSix)).Append(" accept\n");
            }
        }

        foreach (var config in configs)
        {
            Reach(text, config.Name, "ip", Set4(config.Id));
            Reach(text, config.Name, "ip6", Set6(config.Id));
            text.Append("\t\toifname \"").Append(config.Name).Append("\" drop\n");
            foreach (var range in Networks(config.Blocked))
            {
                text.Append("\t\tiifname \"").Append(config.Name).Append("\" ").Append(Family(range))
                    .Append(" daddr ").Append(range).Append(" reject\n");
            }
        }

        text.Append("\t}\n");
    }

    private static void Reach(StringBuilder text, string name, string family, string set)
    {
        text.Append("\t\toifname \"").Append(name).Append("\" ").Append(family).Append(" daddr @").Append(set)
            .Append(" accept\n");
    }

    // The addresses of an endpoint that take a new connection from the network of the tunnel.
    private static IReadOnlyList<AwgAllowedIp> Open(IReadOnlyList<TunnelClient> clients, ServerConfig config) =>
    [
        .. clients
            .Where(client => client.ConfigId == config.Id
                && InboundAccessPolicy.Taken(client, config) is null
                && InboundAccessPolicy.Legacy(client, config) == ClientInbound.Network)
            .SelectMany(client => Points(client.Address))
    ];

    private static void SourceSets(StringBuilder text, TunnelClient target, InboundAccessPolicy policy,
        IReadOnlyList<ServerConfig> configs, IReadOnlyList<TunnelClient> clients)
    {
        var sources = InboundSources.Clients(policy, target, configs, clients);
        foreach (var six in new[] { false, true })
        {
            var values = sources.SelectMany(source => Points(source.Address).Where(range => range.IsSix == six)
                .Select(range => $"\"{configs.First(config => config.Id == source.ConfigId).Name}\" . {range.Address}"))
                .Distinct(StringComparer.Ordinal).ToArray();
            text.Append("\tset ").Append(SourceSet(target.Id, six)).Append(" {\n\t\ttype ifname . ")
                .Append(six ? "ipv6_addr" : "ipv4_addr").Append("\n");
            if (values.Length > 0)
            {
                text.Append("\t\telements = { ").Append(string.Join(", ", values)).Append(" }\n");
            }

            text.Append("\t}\n\n");
        }
    }

    private static void Output(StringBuilder text,
        IReadOnlyList<(TunnelClient Client, ServerConfig Config, InboundAccessPolicy? Policy)> access)
    {
        text.Append("\tchain output {\n\t\ttype filter hook output priority filter; policy accept;\n")
            .Append("\t\tct state established,related accept\n")
            .Append("\t\ticmpv6 type { destination-unreachable, packet-too-big, time-exceeded, parameter-problem, nd-neighbor-solicit, nd-neighbor-advert } accept\n");
        foreach (var one in access)
        {
            foreach (var range in Points(one.Client.Address))
            {
                var match = $"\t\toifname \"{one.Config.Name}\" {Family(range)} daddr {range}";
                if (one.Client.Disconnect)
                {
                    text.Append(match).Append(" tcp dport ").Append(ClientServicePorts.Disconnect).Append(" accept\n");
                }

                text.Append(match).Append(one.Policy is { Server: true } or { All: true } ? " accept\n" : " drop\n");
            }
        }

        text.Append("\t}\n");
    }

    private static string SourceSet(long id, bool six) =>
        string.Create(CultureInfo.InvariantCulture, $"src{id}{(six ? "v6" : "v4")}");

    private static string Set4(long configId) => Name(configId, "v4");

    private static string Set6(long configId) => Name(configId, "v6");

    private static string Name(long configId, string family) =>
        string.Create(CultureInfo.InvariantCulture, $"in{configId}{family}");

    private static string Family(AwgAllowedIp range) => range.IsSix ? "ip6" : "ip";

    private static AwgAllowedIp? Range(string text) =>
        AwgAllowedIp.TryParse(text, out var found) ? found : null;

    private static IReadOnlyList<AwgAllowedIp> Points(IReadOnlyList<string> addresses) =>
    [
        .. addresses
            .Select(Range)
            .OfType<AwgAllowedIp>()
            .Select(found => new AwgAllowedIp(found.Address, found.IsSix ? (byte)128 : (byte)32))
    ];

    private static IReadOnlyList<AwgAllowedIp> Networks(IReadOnlyList<string> ranges) =>
    [
        .. ranges
            .Select(range => AwgAllowedIp.TryParse(range, out var found) ? found.Network() : null)
            .OfType<AwgAllowedIp>()
    ];
}
