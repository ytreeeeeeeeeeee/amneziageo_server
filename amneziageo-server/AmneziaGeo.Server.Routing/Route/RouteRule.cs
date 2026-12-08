namespace AmneziaGeo.Server.Routing.Route;

/// <summary>
/// One routing rule, as the panel holds it.
/// </summary>
public sealed record RouteRule
{
    public string? ProxyChoice { get; init; }

    /// <summary>
    /// The number the panel keeps the rule under.
    /// </summary>
    public long Id { get; init; }

    public IReadOnlyList<long> RuleIds { get; init; } = [];

    public IReadOnlyList<TrafficRule> Criteria { get; init; } = [];

    public bool IsDefault => Criteria is [{ DefaultKey: RouteDefaults.FallbackKey }];

    public bool IsBundled => IsDefault || Criteria is [{ DefaultKey: RouteDefaults.LocalKey }];

    /// <summary>
    /// The name the rule is shown under.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Where the rule stands among the others.
    /// </summary>
    public int Position { get; init; }

    /// <summary>
    /// Whether the rule is put on the host.
    /// </summary>
    public bool IsEnabled { get; init; } = true;

    /// <summary>
    /// What happens to the traffic the rule matches.
    /// </summary>
    public string Action { get; init; } = RouteAction.Out;

    /// <summary>
    /// The outbound the traffic leaves through.
    /// </summary>
    public string Outbound { get; init; } = string.Empty;

    /// <summary>
    /// What the traffic goes to: geo keys, domains and address ranges.
    /// </summary>
    public IReadOnlyList<string> Targets { get; init; } = [];

    /// <summary>
    /// Names the resolvers.
    /// </summary>
    public IReadOnlyList<string> Dns { get; init; } = [];

    /// <summary>
    /// Names the resolvers of selected balancer members.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> DnsMembers { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>
    /// Identifies a destination filter.
    /// </summary>
    public bool HasTargets => Criteria.Count > 0 ? Criteria.All(rule => rule.Targets.Count > 0) : Targets.Count > 0;

    /// <summary>
    /// The clients of the panel the traffic comes from, by name.
    /// </summary>
    public IReadOnlyList<string> Clients { get; init; } = [];

    /// <summary>
    /// The interfaces the traffic comes in on.
    /// </summary>
    public IReadOnlyList<string> Inbounds { get; init; } = [];

    /// <summary>
    /// The ports the traffic goes to, single or as a range.
    /// </summary>
    public IReadOnlyList<string> Ports { get; init; } = [];

    /// <summary>
    /// The ports the traffic comes from, single or as a range.
    /// </summary>
    public IReadOnlyList<string> SourcePorts { get; init; } = [];

    /// <summary>
    /// The protocol the traffic carries.
    /// </summary>
    public string Protocol { get; init; } = RouteProtocol.Any;

    /// <summary>
    /// When the rule was added.
    /// </summary>
    public DateTimeOffset CreatedUtc { get; init; }

    /// <summary>
    /// When the rule was last changed.
    /// </summary>
    public DateTimeOffset UpdatedUtc { get; init; }
}
