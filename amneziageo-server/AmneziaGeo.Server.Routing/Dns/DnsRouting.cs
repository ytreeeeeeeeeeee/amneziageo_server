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
    internal DnsPath? Path { get; init; }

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
        => Select(plan, new DnsRouteQuestion(name, client, inbound, rule), turn, null);

    internal static DnsResolution Recheck(RoutePlan? plan, DnsPath path) =>
        Select(plan, path.Question, 0, path.Fault is null or "no-default-dns" or "no-rule-dns" ? path.Outbound : null);

    internal const string CheckName = "example.com";

    internal static IEnumerable<DnsResolution> Applied(RoutePlan plan)
    {
        foreach (var leg in plan.Legs.Where(one => !one.IsBlock && CanResolveNames(one)))
        {
            var question = new DnsRouteQuestion(CheckName, null, null, leg.Rule.Id) { Applied = true };
            var balancer = plan.Ways.Balancer(leg.Rule.Outbound);
            var outgoing = !leg.Exit.FamiliesDiffer && balancer is { IsEnabled: true, Strategy: BalanceStrategy.Random or BalanceStrategy.Round or BalanceStrategy.Sticky }
                ? plan.Ways.Members(balancer).Available.FirstOrDefault()?.Name
                : null;
            if (leg.Rule.Criteria.Count == 0 && (!leg.Rule.HasTargets || leg.Domains.Count > 0))
            {
                yield return ForLeg(plan, question, leg, null, 0, outgoing);
            }

            foreach (var criterion in leg.Rule.Criteria.Where(one => UsesDns(leg, one)))
            {
                yield return ForLeg(plan, question with { Criterion = criterion.Id }, leg, criterion, 0, outgoing);
            }
        }
    }

    private static DnsResolution Select(RoutePlan? plan, DnsRouteQuestion question, long turn, string? outgoing)
    {
        var name = question.Name;
        var forced = question.Rule is { } id
            ? plan?.Legs.FirstOrDefault(one => one.Rule.Id == id && CanResolveNames(one))
            : null;
        var leg = question.Rule.HasValue && (question.Applied || forced is null || Criterion(forced, name)?.DnsMode != TrafficDnsMode.Skip)
            ? forced
            : plan?.Legs.FirstOrDefault(one => Matches(one, name, question.Client, question.Inbound));
        if (leg is null)
        {
            return Closed("no-dns-rule", "no routing entry selects a name server");
        }

        if (leg.IsBlock)
        {
            return Closed("dns-blocked", "the routing entry blocks the name");
        }

        var criterion = question.Applied
            ? leg.Rule.Criteria.FirstOrDefault(one => one.Id == question.Criterion)
            : Criterion(leg, name);
        if (question.Applied && (criterion?.Id != question.Criterion
            || criterion is null && (leg.Rule.Criteria.Count != 0 || leg.Rule.HasTargets && leg.Domains.Count == 0)
            || criterion is not null && !UsesDns(leg, criterion)))
        {
            return Closed("no-dns-rule", "no routing entry selects a name server");
        }

        return ForLeg(plan!, question, leg, criterion, turn, outgoing);
    }

    private static DnsResolution ForLeg(RoutePlan plan, DnsRouteQuestion question, RouteLeg leg, TrafficRule? criterion,
        long turn, string? outgoing)
    {
        var inherited = criterion?.DnsMode == TrafficDnsMode.Default;
        var servers = criterion?.Dns ?? leg.Rule.Dns;
        var members = criterion?.DnsMembers ?? leg.Rule.DnsMembers;
        var entry = new DnsFailureSource("entry", leg.Rule.Id, leg.Rule.Name);
        var owner = criterion is not null && leg.Rule.Criteria.Count > 1
            ? new DnsFailureSource("rule", criterion.Id, criterion.Name)
            : entry;
        var system = new DnsFailureSource("system", null, string.Empty);
        if (criterion?.DnsMode == TrafficDnsMode.System)
        {
            return Identified(ForSystem(plan), plan, question, system, null);
        }

        if (leg.IsDirect)
        {
            return Identified(Resolve(inherited ? plan.HostDns : servers, DnsWay.Host, inherited),
                plan, question, inherited ? system : owner, null);
        }

        var ways = plan.Ways;
        var balancer = ways.Balancer(leg.Rule.Outbound);
        if (!leg.Exit.FamiliesDiffer || question.Family is not null)
        {
            return SelectWay(question.Family);
        }

        var candidates = new[] { SelectWay(AddressFamily.InterNetwork), SelectWay(AddressFamily.InterNetworkV6) };
        var available = candidates.Where(one => one.Way.Fault is null).ToArray();
        return available.Length == 0
            ? candidates.FirstOrDefault(one => one.Way.Fault?.Code == "unsupported-ip-family")
                ?? candidates[0]
            : available[0] with { Alternates = available[1..] };

        DnsResolution SelectWay(AddressFamily? family)
        {
            var query = question with { Family = family };
            DnsResolution ResolveFamily(IReadOnlyList<string> values, DnsWay way, bool defaults) =>
                Resolve(ForFamily(values, family), way, defaults);

            var picked = Pick(leg.Rule.Outbound, balancer, ways, query.Client, turn, outgoing, family);
            var selected = ways.Outbound(picked.Outbound);
            if (picked.Fault is not null || picked.Mark is null)
            {
                var route = ways.Outbound(leg.Rule.Outbound);
                var source = balancer is not null ? BalancerSource(balancer)
                    : route is not null ? OutboundSource(route)
                    : entry;
                return Identified(new DnsResolution([], picked), plan, query, source, selected ?? route, leg.Rule.Outbound);
            }

            if (!inherited)
            {
                return Identified(ResolveFamily(members.TryGetValue(picked.Outbound, out var specific) ? specific : servers, picked, false),
                    plan, query, owner, selected);
            }

            if (balancer is { Dns.Count: > 0 })
            {
                return Identified(ResolveFamily(balancer.Dns, picked, true), plan, query, BalancerSource(balancer), selected);
            }

            if (selected is { Kind: OutboundKind.Local, Dns.Count: 0 })
            {
                return Identified(ResolveFamily(plan.HostDns, picked, true), plan, query, system, selected);
            }

            return Identified(ResolveFamily(selected?.Dns ?? [], picked, true), plan, query,
                selected is not null ? OutboundSource(selected) : entry, selected);
        }
    }

    private static DnsWay Pick(string target, Balancer? balancer, RouteWays ways, IPAddress? client, long turn, string? outgoing, AddressFamily? family)
    {
        if (outgoing is { Length: > 0 } && ways.Outbound(outgoing) is { IsEnabled: true } held
            && DnsExit.Supports(held, family)
            && (target == outgoing || balancer is { IsEnabled: true } && balancer.Members.Contains(outgoing, StringComparer.Ordinal)))
        {
            return new DnsWay(held.Mark, held.Name, null);
        }

        return balancer is { Strategy: BalanceStrategy.Sticky } && client is not null
            ? DnsSticky.Way(balancer, ways, client, family)
            : DnsExit.Way(target, ways, turn, family);
    }

    private static DnsFailureSource BalancerSource(Balancer balancer) =>
        new("balancer", balancer.Id, balancer.Name);

    private static DnsFailureSource OutboundSource(OutboundConfig outbound) =>
        new("outbound", outbound.Id, outbound.Name);

    private static DnsResolution Identified(
        DnsResolution resolution, RoutePlan plan, DnsRouteQuestion question, DnsFailureSource source, OutboundConfig? outbound, string? target = null)
    {
        var through = Through(resolution, outbound);
        return through with
        {
            Path = new DnsPath(plan, question, source, outbound, through.Servers, through.Way.Fault?.Code, target),
        };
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

    private static bool AllowsAnyName(RouteRule rule) =>
        rule.Protocol == RouteProtocol.Any && rule.Ports.Count == 0 && rule.SourcePorts.Count == 0;

    private static bool CanResolveNames(RouteLeg leg) =>
        leg.IsOnHost && leg.Rule.Protocol != RouteProtocol.BitTorrent
        && (leg.Domains.Count > 0 || AllowsAnyName(leg.Rule));

    private static bool UsesDns(RouteLeg leg, TrafficRule criterion) =>
        criterion.DnsMode != TrafficDnsMode.Skip
        && (criterion.Targets.Count == 0 ? AllowsAnyName(leg.Rule) : leg.DnsCriteria.ContainsKey(criterion.Id));

    private static TrafficRule? Criterion(RouteLeg leg, string name) =>
        leg.Rule.Criteria.FirstOrDefault(one =>
            one.Targets.Count == 0
                ? AllowsAnyName(leg.Rule)
                : leg.DnsCriteria.TryGetValue(one.Id, out var matcher) && matcher.Matches(name));

    private static bool Matches(RouteLeg leg, string name, IPAddress? client, string? inbound)
    {
        var rule = leg.Rule;
        if (!CanResolveNames(leg))
        {
            return false;
        }

        if (rule.Clients.Count > 0 && (client is null || !leg.AcceptsDnsSource(client)))
        {
            return false;
        }

        if (rule.Inbounds.Count > 0 && (inbound is null || !rule.Inbounds.Contains(inbound, StringComparer.Ordinal)))
        {
            return false;
        }

        return (!rule.HasTargets && AllowsAnyName(rule)
                || (leg.DnsMatcher ?? new DomainMatcher(leg.Domains)).Matches(name))
            && Criterion(leg, name)?.DnsMode != TrafficDnsMode.Skip;
    }
}
