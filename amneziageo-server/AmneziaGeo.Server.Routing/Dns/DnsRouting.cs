using System.Net;
using System.Net.Sockets;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Route;
using AmneziaGeo.Server.Routing.Outbound;

namespace AmneziaGeo.Server.Routing.Dns;

/// <summary>
/// Selects resolver servers and their route.
/// </summary>
public sealed record DnsResolution(IReadOnlyList<string> Servers, DnsWay Way)
{
    public string Device { get; init; } = string.Empty;

    public IReadOnlyList<string> SourceAddresses { get; init; } = [];

    public IReadOnlyList<DnsResolution> Alternates { get; init; } = [];
    public string Key => $"{Way.Mark}:{Way.Outbound}:{Device}\n{string.Join('\n', SourceAddresses)}\n{string.Join('\n', Servers)}";
}

/// <summary>
/// Identifies a client interface.
/// </summary>
public sealed record DnsOrigin(IPNetwork Network, string Inbound);

/// <summary>
/// Selects DNS policies from routing rules.
/// </summary>
public static class DnsRouting
{
    public static DnsResolution Select(
        RoutePlan? plan,
        string name,
        IPAddress? client = null,
        string? inbound = null,
        long turn = 0,
        long? rule = null)
    {
        var forced = rule is { } id
            ? plan?.Legs.FirstOrDefault(one => one.Rule.Id == id && one.IsOnHost && one.Rule.Protocol != RouteProtocol.BitTorrent)
            : null;
        var leg = rule.HasValue && (forced is null || Criterion(forced, name)?.DnsMode != TrafficDnsMode.Skip)
            ? forced
            : plan?.Legs.FirstOrDefault(one => Matches(one, name, client, inbound));
        if (leg is null)
        {
            return Closed("no-dns-rule", "no routing entry selects a name server");
        }

        if (leg.IsBlock)
        {
            return Closed("dns-blocked", "the routing entry blocks the name");
        }

        var criterion = Criterion(leg, name);
        var inherited = criterion?.DnsMode == TrafficDnsMode.Default;
        var servers = criterion?.Dns ?? leg.Rule.Dns;
        var members = criterion?.DnsMembers ?? leg.Rule.DnsMembers;
        if (leg.IsDirect)
        {
            return Resolve(inherited ? plan!.HostDns : servers, DnsWay.Host, inherited);
        }

        var ways = plan!.Ways;
        var balancer = ways.Balancer(leg.Rule.Outbound);
        if (!leg.Exit.FamiliesDiffer)
        {
            return SelectWay(null);
        }

        var candidates = new[] { SelectWay(AddressFamily.InterNetwork), SelectWay(AddressFamily.InterNetworkV6) };
        var available = candidates.Where(one => one.Way.Fault is null).ToArray();
        return available.Length == 0
            ? candidates.FirstOrDefault(one => one.Way.Fault?.Code == "unsupported-ip-family")
                ?? Closed("unsupported-ip-family", "the route cannot reach a configured DNS server in its IP family")
            : available[0] with { Alternates = available[1..] };

        DnsResolution SelectWay(AddressFamily? family)
        {
            var picked = balancer is { Strategy: BalanceStrategy.Sticky } && client is not null
                ? DnsSticky.Way(balancer, ways, client, family)
                : DnsExit.Way(leg.Rule.Outbound, ways, turn, family);
            if (picked.Fault is not null || picked.Mark is null)
            {
                return new DnsResolution([], picked);
            }

            var selected = ways.Outbound(picked.Outbound);
            if (inherited)
            {
                var defaults = balancer is { Dns.Count: > 0 } ? balancer.Dns
                    : selected is { Dns.Count: > 0 } ? selected.Dns
                    : selected?.Kind == OutboundKind.Local ? plan.HostDns
                    : [];

                return Through(Resolve(ForFamily(defaults, family), picked, true), selected);
            }

            return Through(Resolve(ForFamily(members.TryGetValue(picked.Outbound, out var specific) ? specific : servers, family),
                    picked, false), selected);
        }
    }

    private static IReadOnlyList<string> ForFamily(IReadOnlyList<string> servers, AddressFamily? family) =>
        family is null ? servers : [.. servers.Where(server => DnsRules.Server(server, out var address)
            && address.Point.AddressFamily == family)];

    public static DnsResolution ForSystem(RoutePlan plan) => Resolve(plan.HostDns, DnsWay.Host, true);

    public static DnsResolution ForServers(IReadOnlyList<string> servers) => Resolve(servers, DnsWay.Host, false);

    public static DnsResolution ForLinked(RoutePlan plan, long? id)
    {
        var link = plan.Ways.Outbounds.FirstOrDefault(one => one.Id == id && OutboundKind.IsAwg(one.Kind));
        if (link is null)
        {
            return Closed("unknown-outbound", "the selected linked server is missing");
        }

        var way = DnsExit.Way(link.Name, plan.Ways);
        return way.Fault is null ? Through(Resolve(link.Dns, way, true), link) : new DnsResolution([], way);
    }

    private static DnsResolution Through(DnsResolution resolution, OutboundConfig? outbound) =>
        outbound is AwgOutboundConfig awg
            ? resolution with { Device = awg.InterfaceName, SourceAddresses = awg.Address }
            : resolution;

    private static DnsResolution Resolve(IReadOnlyList<string> servers, DnsWay way, bool inherited) =>
        servers.Count == 0
            ? Closed(inherited ? "no-default-dns" : "no-rule-dns", "the selected DNS source has no name server")
            : new DnsResolution(servers, way);

    private static DnsResolution Closed(string code, string message) =>
        new([], DnsWay.Closed(code, message));

    private static TrafficRule? Criterion(RouteLeg leg, string name) =>
        leg.Rule.Criteria.FirstOrDefault(one =>
            one.Targets.Count == 0 || leg.DnsCriteria.TryGetValue(one.Id, out var matcher) && matcher.Matches(name));

    private static bool Matches(RouteLeg leg, string name, IPAddress? client, string? inbound)
    {
        var rule = leg.Rule;
        if (!leg.IsOnHost || rule.Protocol == RouteProtocol.BitTorrent)
        {
            return false;
        }

        if (rule.Clients.Count > 0 && (client is null || !RouteProbe.Within(leg.Sources4.Concat(leg.Sources6), client)))
        {
            return false;
        }

        if (rule.Inbounds.Count > 0 && (inbound is null || !rule.Inbounds.Contains(inbound, StringComparer.Ordinal)))
        {
            return false;
        }

        return (!rule.HasTargets || (leg.DnsMatcher ?? new DomainMatcher(leg.Domains)).Matches(name))
            && Criterion(leg, name)?.DnsMode != TrafficDnsMode.Skip;
    }
}
