using AmneziaGeo.Server.Awg.Config;

namespace AmneziaGeo.Server.Awg.Client;

/// <summary>
/// What the file of a client takes in place of the settings of its endpoint.
/// </summary>
public sealed record ClientTemplate
{
    /// <summary>
    /// The number the panel holds the template under.
    /// </summary>
    public long Id { get; init; }

    public bool IsDefault { get; init; }

    /// <summary>
    /// The name the template is listed under.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// The geo keys, networks, addresses and domains the ranges come from.
    /// </summary>
    public IReadOnlyList<string> Entries { get; init; } = [];

    /// <summary>
    /// The ranges the client routes into the tunnel.
    /// </summary>
    public IReadOnlyList<string> AllowedIps { get; init; } = [];

    /// <summary>
    /// The entries nothing was found for.
    /// </summary>
    public IReadOnlyList<string> Missed { get; init; } = [];

    /// <summary>
    /// The name servers the client asks.
    /// </summary>
    public IReadOnlyList<string> Dns { get; init; } = [];

    /// <summary>
    /// Where the name servers of the files of the clients come from.
    /// </summary>
    public DnsChoice DnsMode { get; init; }

    /// <summary>
    /// The packet size the client takes.
    /// </summary>
    public int? Mtu { get; init; }

    /// <summary>
    /// The seconds between the empty packets the client sends.
    /// </summary>
    public int? Keepalive { get; init; }

    /// <summary>
    /// Whether the resolver answers the names of the entries with stand-in addresses.
    /// </summary>
    public bool StandIns { get; init; }

    /// <summary>
    /// Tells whether the template routes domain names.
    /// </summary>
    public bool RoutesByName() => StandIns && Entries.Any(entry =>
        entry.StartsWith("domain:", StringComparison.OrdinalIgnoreCase)
        || entry.StartsWith("geosite:", StringComparison.OrdinalIgnoreCase));

    public TemplateRoutingDns? RoutingDns { get; init; }

    public TemplateDnsSnapshot? DnsSnapshot { get; init; }

    /// <summary>
    /// The numbers of the routing presets the clients of the template are handed, in the order they get them.
    /// </summary>
    public IReadOnlyList<long> Presets { get; init; } = [];

    /// <summary>
    /// The transport proxies published to the clients.
    /// </summary>
    public IReadOnlyList<long> ProxyIds { get; init; } = [];

    public bool ProxyFailover { get; init; }

    /// <summary>
    /// Whether the application of a client routes the configuration by the routing presets of the template alone.
    /// </summary>
    public bool PresetsOnly { get; init; }

    /// <summary>
    /// Limits the traffic of clients.
    /// </summary>
    public TrafficLimits? Limits { get; init; }

    /// <summary>
    /// When the ranges were last worked out.
    /// </summary>
    public DateTimeOffset? RefreshedUtc { get; init; }

    /// <summary>
    /// When the template was added.
    /// </summary>
    public DateTimeOffset CreatedUtc { get; init; }

    /// <summary>
    /// When the template was last changed.
    /// </summary>
    public DateTimeOffset UpdatedUtc { get; init; }
}
