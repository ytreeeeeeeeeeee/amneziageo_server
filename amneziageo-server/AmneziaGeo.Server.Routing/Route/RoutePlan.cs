using System.Net;
using System.Net.Sockets;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Outbound;
using AmneziaGeo.Server.Routing.Probe;

namespace AmneziaGeo.Server.Routing.Route;

/// <summary>
/// One rule with everything the host needs to carry it out.
/// </summary>
/// <param name="Rule">The rule as the panel holds it.</param>
/// <param name="Exit">The marks that send the traffic out, and how one of them is picked.</param>
/// <param name="Cidrs4">The IPv4 ranges the rule matches by.</param>
/// <param name="Cidrs6">The IPv6 ranges the rule matches by.</param>
/// <param name="Domains">The names the rule matches by.</param>
/// <param name="Sources4">The IPv4 addresses of the clients the rule names.</param>
/// <param name="Sources6">The IPv6 addresses of the clients the rule names.</param>
/// <param name="Fault">Why the rule stays off the host, or null when it goes on.</param>
public sealed record RouteLeg(
    RouteRule Rule,
    RouteExit Exit,
    IReadOnlyList<string> Cidrs4,
    IReadOnlyList<string> Cidrs6,
    IReadOnlyList<GeoDomain> Domains,
    IReadOnlyList<string> Sources4,
    IReadOnlyList<string> Sources6,
    RouteFault? Fault)
{
    /// <summary>
    /// The mark the traffic of the rule carries.
    /// </summary>
    public uint Mark => Exit.Mark;

    internal IPNetwork[]? DnsSources4 { get; init; }
    internal IPNetwork[]? DnsSources6 { get; init; }

    internal bool AcceptsDnsSource(IPAddress address)
    {
        var networks = address.AddressFamily == AddressFamily.InterNetwork ? DnsSources4 : DnsSources6;
        if (networks is null)
        {
            var sources = Sources4.Concat(Sources6);
            return RouteProbe.Within(sources, address);
        }

        foreach (var network in networks)
        {
            if (network.Contains(address))
            {
                return true;
            }
        }

        return false;
    }

    public DomainMatcher? DnsMatcher { get; init; }

    public IReadOnlyDictionary<long, DomainMatcher> DnsCriteria { get; init; } = new Dictionary<long, DomainMatcher>();

    /// <summary>
    /// Tells whether the rule goes on the host.
    /// </summary>
    public bool IsLive => Rule.IsEnabled && Fault is null;

    /// <summary>
    /// Tells whether the rule drops what it matches while its way out carries nothing.
    /// </summary>
    public bool IsHeld => Rule.IsEnabled && Fault is { IsWayGone: true };

    /// <summary>
    /// Tells whether the rule is written into the ruleset, either sending traffic out or holding it back.
    /// </summary>
    public bool IsOnHost => IsLive || IsHeld;

    /// <summary>
    /// Tells whether the rule drops what it matches.
    /// </summary>
    public bool IsBlock => Rule.Action == RouteAction.Block;

    /// <summary>
    /// Tells whether the rule sends what it matches out the way the host sends its own.
    /// </summary>
    public bool IsDirect => Rule.Action == RouteAction.Direct;

    /// <summary>
    /// Tells whether the rule matches by the clients the traffic comes from.
    /// </summary>
    public bool IsBySource => Rule.Clients.Count > 0;
}

/// <summary>
/// The outbounds and balancers the rules leave through, with the ones carrying traffic marked.
/// </summary>
/// <param name="Outbounds">Every outbound the panel holds.</param>
/// <param name="Balancers">Every balancer the panel holds.</param>
/// <param name="Alive">The outbounds that carry traffic, or null when the host was not read yet.</param>
public sealed record RouteWays(
    IReadOnlyList<OutboundConfig> Outbounds,
    IReadOnlyList<Balancer> Balancers,
    IReadOnlySet<string>? Alive)
{
    private const int MinimumLossDifferencePercent = 10;

    /// <summary>
    /// The ways out of a panel that holds no outbound.
    /// </summary>
    public static readonly RouteWays None = new([], [], null);

    public IReadOnlyDictionary<string, double> Latencies { get; init; } = new Dictionary<string, double>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, OutboundState> Paths { get; init; } = new Dictionary<string, OutboundState>(StringComparer.Ordinal);

    /// <summary>
    /// Selects the enabled paths a balancer can use.
    /// </summary>
    public (OutboundConfig[] Enabled, OutboundConfig[] Available) Members(Balancer balancer, AddressFamily? family = null)
    {
        var enabled = balancer.Members.Select(Outbound).OfType<OutboundConfig>()
            .Where(member => member.IsEnabled && family switch
            {
                AddressFamily.InterNetwork => member.SupportsIpv4,
                AddressFamily.InterNetworkV6 => member.SupportsIpv6,
                _ => true,
            }).ToArray();
        var live = enabled.Where(member => IsAlive(member.Name)).ToArray();
        if (live.Length > 0)
        {
            return (enabled, live);
        }

        var ready = enabled.Where(HasInstalledTunnel).ToArray();
        return (enabled, ready.Length < 2 ? ready : [LeastLoss(ready)]);
    }

    private OutboundConfig LeastLoss(OutboundConfig[] ready)
    {
        var answering = ready.Where(member => Paths[member.Name].IsAlive).ToArray();
        var choices = answering.Length > 0 ? answering : ready;
        var first = choices[0];
        if (choices.Any(member => !string.Equals(member.Probe, first.Probe, StringComparison.OrdinalIgnoreCase)
            || Paths[member.Name].Probe is not { Attempts: >= ProbeDefaults.MinAttempts }))
        {
            return first;
        }

        var best = choices.MinBy(Loss)!;
        var usual = Paths[first.Name].Probe!;
        var lower = Paths[best.Name].Probe!;
        var difference = usual.Missed * lower.Attempts - lower.Missed * usual.Attempts;
        return difference * 100 >= MinimumLossDifferencePercent * usual.Attempts * lower.Attempts ? best : first;
    }

    private double Loss(OutboundConfig member)
    {
        var reading = Paths[member.Name].Probe!;
        return (double)reading.Missed / reading.Attempts;
    }

    /// <summary>
    /// Picks a live member by latency or priority.
    /// </summary>
    public OutboundConfig Preferred(Balancer balancer, IReadOnlyList<OutboundConfig> live)
    {
        if (balancer.Strategy != BalanceStrategy.Best || live.Count < 2 || live[0].Probe.Length == 0
            || live.Any(one => !string.Equals(one.Probe, live[0].Probe, StringComparison.OrdinalIgnoreCase)
                || !Latencies.ContainsKey(one.Name)))
        {
            return live[0];
        }

        return live.MinBy(one => Latencies[one.Name])!;
    }

    /// <summary>
    /// Returns the outbound under a name, or null when the panel holds none.
    /// </summary>
    public OutboundConfig? Outbound(string name) =>
        Outbounds.FirstOrDefault(one => string.Equals(one.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// Returns the balancer under a name, or null when the panel holds none.
    /// </summary>
    public Balancer? Balancer(string name) =>
        Balancers.FirstOrDefault(one => string.Equals(one.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// Tells whether an outbound carries traffic.
    /// </summary>
    public bool IsAlive(string name) => Alive is null || Alive.Contains(name);

    public bool CanUse(OutboundConfig outbound) =>
        outbound.IsEnabled && (IsAlive(outbound.Name) || HasInstalledTunnel(outbound));

    private bool HasInstalledTunnel(OutboundConfig outbound) =>
        OutboundKind.IsAwg(outbound.Kind) && Paths.ContainsKey(outbound.Name);
}

/// <summary>
/// Every rule the panel holds, expanded over the geo databases and the outbounds.
/// </summary>
/// <param name="Legs">The rules in the order they are read in.</param>
/// <param name="Inbound">The interfaces the clients arrive on.</param>
public sealed record RoutePlan(IReadOnlyList<RouteLeg> Legs, IReadOnlyList<string> Inbound)
{
    private IReadOnlyList<DnsOrigin> _dnsOrigins = [];
    private DnsOriginIndex _dnsOriginIndex = DnsOriginIndex.Empty;

    public IReadOnlyList<DnsOrigin> DnsOrigins
    {
        get => _dnsOrigins;
        init
        {
            _dnsOrigins = value;
            _dnsOriginIndex = value.Count == 0 ? DnsOriginIndex.Empty : new DnsOriginIndex(value);
        }
    }

    internal DnsOriginIndex DnsOriginLookup => _dnsOriginIndex;

    public IReadOnlyList<string> HostDns { get; init; } = [];

    /// <summary>
    /// The resolver the clients of the tunnels are given.
    /// </summary>
    public DnsSettings Dns { get; init; } = DnsDefaults.Settings;

    /// <summary>
    /// The outbounds and balancers the rules were expanded over.
    /// </summary>
    public RouteWays Ways { get; init; } = RouteWays.None;

    /// <summary>
    /// The log group the new connections of the clients go to, or null while the log is off.
    /// </summary>
    public ushort? Journal { get; init; }

    /// <summary>
    /// What the firewall hands over so that the panel reads the names of the connections, or null while it reads none.
    /// </summary>
    public RouteReading? Reading { get; init; }

    /// <summary>
    /// Whether the resolver answers clients with stand-in addresses the host leads to the real ones.
    /// </summary>
    public bool StandIns { get; init; }

    /// <summary>
    /// The interfaces whose clients the firewall of the host keeps from the resolver.
    /// </summary>
    public IReadOnlyList<string> Unanswered { get; init; } = [];

    /// <summary>
    /// The interfaces whose clients the resolver answers.
    /// </summary>
    public IReadOnlyList<string> Answered => [.. Inbound.Where(name => !Unanswered.Contains(name, StringComparer.Ordinal))];

    /// <summary>
    /// Tells whether a rule on the host matches by name.
    /// </summary>
    public bool HasNames => Legs.Any(leg => leg.IsOnHost && leg.Domains.Count > 0);

    /// <summary>
    /// Expands the rules over the geo index, the outbounds and the balancers the panel holds.
    /// </summary>
    public static RoutePlan Build(
        IReadOnlyList<RouteRule> rules,
        IReadOnlyList<OutboundConfig> outbounds,
        GeoIndex index,
        IReadOnlyList<string> inbound,
        DnsSettings? dns = null,
        IReadOnlyList<Balancer>? balancers = null,
        IReadOnlySet<string>? alive = null,
        IReadOnlyList<TunnelClient>? clients = null,
        RouteBasic? basic = null,
        IReadOnlyDictionary<string, double>? latencies = null,
        IReadOnlyDictionary<string, OutboundState>? paths = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(outbounds);
        ArgumentNullException.ThrowIfNull(inbound);

        var ways = new RouteWays(outbounds, balancers ?? [], alive);
        if (latencies is not null)
        {
            ways = ways with { Latencies = latencies };
        }
        if (paths is not null)
        {
            ways = ways with { Paths = paths };
        }
        var interfaces = inbound.Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var known = new RouteKnown(clients ?? [], interfaces);
        var identities = rules.Select(rule => rule.Id).ToHashSet();
        var ordered = (basic ?? RouteBasic.Empty).Rules()
            .Where(rule => !identities.Contains(rule.Id))
            .Concat(rules)
            .OrderBy(rule => rule.Position)
            .ToArray();
        var requested = ordered.SelectMany(Targets).Select(RouteRules.Target).OfType<GeoRule>();
        index.Preload(requested);

        var legs = ordered.Select(rule => Leg(rule, ways, index, known))
            .Select(leg => leg with { DnsMatcher = new DomainMatcher(leg.Domains) })
            .ToArray();

        return new RoutePlan(legs, interfaces)
        {
            Dns = dns ?? DnsDefaults.Settings,
            Ways = ways,
        };
    }

    private static IEnumerable<string> Targets(RouteRule rule) =>
        rule.Criteria.Count == 0 ? rule.Targets
            : rule.Criteria.SelectMany(one => one.Targets).Distinct(StringComparer.OrdinalIgnoreCase);

    private static RouteLeg Leg(RouteRule rule, RouteWays ways, GeoIndex index, RouteKnown known)
    {
        var targets = Targets(rule).Select(RouteRules.Target).OfType<GeoRule>().ToArray();
        var found = GeoMaterializer.Materialize(targets, index);
        var cidrs4 = found.Cidrs.Where(cidr => !cidr.Contains(':', StringComparison.Ordinal)).Distinct().ToArray();
        var cidrs6 = found.Cidrs.Where(cidr => cidr.Contains(':', StringComparison.Ordinal)).Distinct().ToArray();
        var sources = known.Addresses(rule.Clients).OfType<AwgAllowedIp>().ToArray();

        var way = Way(rule, ways);

        return new RouteLeg(
            rule,
            way.Exit,
            cidrs4,
            cidrs6,
            found.Domains,
            [.. Family(sources, AddressFamily.InterNetwork)],
            [.. Family(sources, AddressFamily.InterNetworkV6)],
            Fault(rule, way.Fault, cidrs4.Length + cidrs6.Length + found.Domains.Count,
                known.Missing(rule)))
        {
            DnsSources4 = Networks(sources, AddressFamily.InterNetwork),
            DnsSources6 = Networks(sources, AddressFamily.InterNetworkV6),
            DnsCriteria = rule.Criteria.Select(one => (one.Id, GeoMaterializer.Materialize(
                    one.Targets.Select(RouteRules.Target).OfType<GeoRule>().ToArray(), index).Domains))
                .Where(one => one.Domains.Count > 0)
                .ToDictionary(one => one.Id, one => new DomainMatcher(one.Domains)),
        };
    }

    private static (RouteExit Exit, RouteFault? Fault) Way(RouteRule rule, RouteWays ways)
    {
        if (rule.Action != RouteAction.Out)
        {
            return (RouteExit.None, null);
        }

        var name = rule.Outbound.Trim();
        if (ways.Outbound(name) is { } outbound)
        {
            if (!outbound.IsEnabled)
            {
                return (RouteExit.None, new RouteFault("outbound-off", $"the outbound '{name}' is turned off"));
            }

            return ways.CanUse(outbound)
                ? (FamilyExit(outbound.SupportsIpv4 ? [outbound.Mark] : [],
                    outbound.SupportsIpv6 ? [outbound.Mark] : [], BalanceStrategy.Priority, 0), null)
                : (RouteExit.None, new RouteFault("outbound-down", $"the outbound '{name}' carries nothing"));
        }

        return ways.Balancer(name) is { } balancer
            ? Spread(balancer, ways)
            : (RouteExit.None, new RouteFault("unknown-outbound", $"there is no outbound called '{name}'"));
    }

    private static (RouteExit Exit, RouteFault? Fault) Spread(Balancer balancer, RouteWays ways)
    {
        if (!balancer.IsEnabled)
        {
            return (RouteExit.None, new RouteFault("balancer-off", $"the balancer '{balancer.Name}' is turned off"));
        }

        var (_, members) = ways.Members(balancer);

        if (members.Length == 0)
        {
            var message = $"nothing the balancer '{balancer.Name}' picks from carries traffic";

            return (RouteExit.None, new RouteFault("no-live-member", message));
        }

        return (FamilyExit(Marks(AddressFamily.InterNetwork), Marks(AddressFamily.InterNetworkV6), balancer.Strategy, balancer.Seed), null);

        uint[] Marks(AddressFamily family)
        {
            var (_, available) = ways.Members(balancer, family);
            return available.Length == 0 ? []
                : BalanceStrategy.Spreads(balancer.Strategy) ? [.. available.Select(one => one.Mark)]
                : [ways.Preferred(balancer, available).Mark];
        }
    }

    private static RouteExit FamilyExit(uint[] four, uint[] six, string strategy, uint seed)
    {
        var union = four.Concat(six).Distinct().ToArray();
        return new(strategy, union)
        {
            Seed = seed,
            Ipv4Marks = four.SequenceEqual(union) ? null : four,
            Ipv6Marks = six.SequenceEqual(union) ? null : six,
        };
    }

    private static IPNetwork[] Networks(IReadOnlyList<AwgAllowedIp> ranges, AddressFamily family) =>
        [.. ranges.Where(range => range.Address.AddressFamily == family)
            .Select(range =>
            {
                var network = range.Network();
                return new IPNetwork(network.Address, range.Cidr);
            }).Distinct()];

    private static IEnumerable<string> Family(IReadOnlyList<AwgAllowedIp> ranges, AddressFamily family) =>
        ranges.Where(range => range.Address.AddressFamily == family).Select(range => range.ToString()).Distinct();

    private static RouteFault? Fault(RouteRule rule, RouteFault? way, int matches, RouteFault? missing)
    {
        if ((RouteRules.Check(rule) ?? missing) is { } broken)
        {
            return broken;
        }

        return rule.HasTargets && matches == 0
            ? new RouteFault("empty-target", "the geo databases carry nothing for what the rule matches by")
            : way;
    }
}

/// <summary>
/// The clients and the interfaces the rules name.
/// </summary>
/// <param name="Clients">Every client the panel holds.</param>
/// <param name="Interfaces">The interfaces the clients arrive on.</param>
public sealed record RouteKnown(IReadOnlyList<TunnelClient> Clients, IReadOnlyList<string> Interfaces)
{
    /// <summary>
    /// Returns the addresses of the named clients.
    /// </summary>
    public IEnumerable<AwgAllowedIp?> Addresses(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        return Clients
            .Where(client => Named(names, client.Name))
            .SelectMany(client => client.Address)
            .Select(address => AwgAllowedIp.TryParse(address, out var range) ? range : null);
    }

    /// <summary>
    /// Returns why a rule names nothing the panel holds, or null when it names something.
    /// </summary>
    public RouteFault? Missing(RouteRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        if (rule.Clients.Count > 0 && !Clients.Any(client => Named(rule.Clients, client.Name)))
        {
            return new RouteFault("unknown-client", "the panel holds none of the clients the rule names");
        }

        return rule.Inbounds.Count > 0 && !rule.Inbounds.Any(name => Interfaces.Contains(name, StringComparer.Ordinal))
            ? new RouteFault("unknown-inbound", "the panel holds none of the interfaces the rule names")
            : null;
    }

    private static bool Named(IReadOnlyList<string> names, string name) =>
        names.Contains(name, StringComparer.OrdinalIgnoreCase);
}
