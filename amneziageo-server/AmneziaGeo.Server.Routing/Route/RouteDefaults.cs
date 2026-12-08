namespace AmneziaGeo.Server.Routing.Route;

/// <summary>
/// What a rule carries before anyone fills it in.
/// </summary>
public static class RouteDefaults
{
    public const string FallbackKey = "route-fallback";

    public const string LocalKey = "route-local-networks";

    public const string LocalName = "Local networks";
    public const string TorrentName = "BitTorrent";
    public const string TorrentKey = "route-bittorrent";
    public const string FallbackName = "Default DNS";

    public static IReadOnlyList<string> LocalNetworks { get; } = ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"];

    public const string InternetOnly = "internet-only";

    public static IReadOnlyList<string> PrivateNetworks { get; } =
    [
        .. Host.OutboundRuleset.Private4, "127.0.0.0/8",
        .. Host.OutboundRuleset.Private6, "::1/128",
    ];
    /// <summary>
    /// Returns an empty rule under a name.
    /// </summary>
    public static RouteRule Fresh(string name) => new()
    {
        Name = name,
        Action = RouteAction.Out,
        Protocol = RouteProtocol.Any,
        IsEnabled = true,
    };
}
