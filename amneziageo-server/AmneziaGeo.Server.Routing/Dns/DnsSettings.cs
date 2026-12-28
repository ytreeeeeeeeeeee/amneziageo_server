using AmneziaGeo.Server.Awg.Config;

namespace AmneziaGeo.Server.Routing.Dns;

/// <summary>
/// The name server the panel runs for the clients of the tunnels.
/// </summary>
public sealed record DnsSettings
{
    /// <summary>
    /// Whether the resolver answers the clients.
    /// </summary>
    public bool IsEnabled { get; init; }

    /// <summary>
    /// The port the resolver takes questions on.
    /// </summary>
    public int Port { get; init; } = DnsDefaults.Port;

    /// <summary>
    /// The addresses the resolver listens on, empty for the addresses of the configurations.
    /// </summary>
    public IReadOnlyList<string> Listen { get; init; } = [];

    /// <summary>
    /// How long an answered address stays in the set of a rule, in minutes.
    /// </summary>
    public int NameMinutes { get; init; } = DnsDefaults.NameMinutes;

    /// <summary>
    /// How many answers are held back, zero for none.
    /// </summary>
    public int CacheSize { get; init; } = DnsDefaults.CacheSize;

    /// <summary>
    /// The minimum TTL for cache admission, in seconds.
    /// </summary>
    public int MinTtl { get; init; } = DnsDefaults.MinTtl;

    /// <summary>
    /// The longest an answer is held back, in seconds.
    /// </summary>
    public int MaxTtl { get; init; } = DnsDefaults.MaxTtl;

    /// <summary>
    /// What the server picks for the name servers of the files of its clients.
    /// </summary>
    public DnsChoice FilesMode { get; init; } = DnsChoice.Routing;

    /// <summary>
    /// The name servers the files name when the server picks its own.
    /// </summary>
    public IReadOnlyList<string> FilesDns { get; init; } = [];

    /// <summary>
    /// What the server picks for the name servers of the files of its clients, with the servers of its own.
    /// </summary>
    public DnsFiles Files => new(FilesMode, FilesDns);

    /// <summary>
    /// How long an answered address stays in the set of a rule.
    /// </summary>
    public TimeSpan NameLifetime => TimeSpan.FromMinutes(NameMinutes);

    public uint Limit(uint ttl) => Math.Min(ttl, (uint)Math.Min(MaxTtl, NameLifetime.TotalSeconds));

    public TimeSpan RouteLifetime(uint ttl) => TimeSpan.FromSeconds(Math.Max(1u, Limit(ttl)));

    /// <summary>
    /// Tells whether the other settings ask anything else of the resolver.
    /// </summary>
    public bool Differs(DnsSettings other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return IsEnabled != other.IsEnabled
            || Port != other.Port
            || !Listen.SequenceEqual(other.Listen, StringComparer.Ordinal)
            || NameMinutes != other.NameMinutes
            || CacheSize != other.CacheSize
            || MinTtl != other.MinTtl
            || MaxTtl != other.MaxTtl;
    }
}
