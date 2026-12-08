using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Device;

namespace AmneziaGeo.Server.Routing.Firewall;

internal sealed record TunnelTraffic(string Inbound, AwgAllowedIp Source, string Outbound,
    IPAddress? Target = null, int Port = 0, string Protocol = "")
{
    public bool Forwarded => Target is null;
}

internal static partial class UfwTraffic
{
    internal static bool Active(string table) =>
        table.Contains("-j ufw-before-input", StringComparison.Ordinal)
        || table.Contains("-j ufw6-before-input", StringComparison.Ordinal);

    internal static string State(string table, TunnelTraffic traffic)
    {
        var chain = traffic.Forwarded ? "forward" : "input";
        var policy = ":" + chain.ToUpperInvariant() + " ";
        var prefix = table.Contains("-j ufw6-before-input", StringComparison.Ordinal) ? "ufw6" : "ufw";
        var rules = "-A " + prefix + "-user-" + chain + " ";
        var lines = table.Split('\n', StringSplitOptions.TrimEntries);
        foreach (var line in lines.Where(one => one.StartsWith(rules, StringComparison.Ordinal)))
        {
            var state = Rule(Words().Matches(line[rules.Length..]), traffic);
            if (state.Length > 0)
            {
                return state;
            }
        }

        return lines.FirstOrDefault(one => one.StartsWith(policy, StringComparison.Ordinal))?.Split(' ')[1] switch
        {
            "ACCEPT" => PortState.Open,
            "DROP" => TunnelFirewall.MissingUserAllow,
            _ => PortState.Unknown,
        };
    }

    private static string Rule(MatchCollection words, TunnelTraffic traffic)
    {
        var partial = false;
        var extra = false;
        var negative = false;
        var verdict = string.Empty;
        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index].Value;
            if (word == "!")
            {
                negative = true;
                continue;
            }

            var value = index + 1 < words.Count ? words[index + 1].Value.Trim('"') : string.Empty;
            var match = word switch
            {
                "-i" => MatchInterface(value, traffic.Inbound),
                "-o" => MatchInterface(value, traffic.Outbound),
                "-s" => MatchSource(value, traffic.Source),
                "-d" => MatchHost(value, traffic.Target),
                "-p" => traffic.Protocol.Length == 0 ? 1 : string.Equals(value, traffic.Protocol, StringComparison.Ordinal) ? 2 : 0,
                "--dport" or "--dports" => traffic.Port == 0 ? 1 : NamesPort(value, traffic.Port) ? 2 : 0,
                _ => -1,
            };
            if (match >= 0)
            {
                if (negative)
                {
                    match = 2 - match;
                }

                if (match == 0)
                {
                    return string.Empty;
                }

                partial |= match == 1;
                negative = false;
                index++;
                continue;
            }

            if (word is "-j" or "-g")
            {
                verdict = value;
                break;
            }

            if (word == "--comment" || word == "-m" && value is "comment" or "udp" or "tcp" or "multiport")
            {
                index++;
                continue;
            }

            extra = true;
        }

        var state = verdict switch
        {
            "ACCEPT" or "ufw-user-limit-accept" or "ufw6-user-limit-accept" => PortState.Open,
            "DROP" or "REJECT" => PortState.Closed,
            "LOG" or "NFLOG" or "" => string.Empty,
            _ => PortState.Unknown,
        };

        return state.Length > 0 && (partial || extra) ? PortState.Unknown : state;
    }

    private static int MatchSource(string value, AwgAllowedIp source)
    {
        if (!AwgAllowedIp.TryParse(value, out var filter) || filter.IsSix != source.IsSix)
        {
            return 0;
        }

        if (filter.Cidr <= source.Cidr && ClientPool.Inside(filter, source.Address))
        {
            return 2;
        }

        return filter.Cidr > source.Cidr && ClientPool.Inside(source, filter.Address) ? 1 : 0;
    }

    private static int MatchHost(string value, IPAddress? target)
    {
        if (!AwgAllowedIp.TryParse(value, out var filter))
        {
            return 0;
        }

        return target is not null ? ClientPool.Inside(filter, target) ? 2 : 0 : filter.Cidr == 0 ? 2 : 1;
    }

    private static int MatchInterface(string rule, string name) =>
        (rule.EndsWith('+') ? name.StartsWith(rule[..^1], StringComparison.Ordinal) : rule == name) ? 2 : 0;

    private static bool NamesPort(string value, int port)
    {
        foreach (var part in value.Split(','))
        {
            var bounds = part.Split(':');
            if (int.TryParse(bounds[0], NumberStyles.None, CultureInfo.InvariantCulture, out var low)
                && (bounds.Length == 1 ? port == low : int.TryParse(bounds[1], NumberStyles.None,
                    CultureInfo.InvariantCulture, out var high) && port >= low && port <= high))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex("\"[^\"]*\"|\\S+")]
    private static partial Regex Words();
}
