using System.Text.Json.Serialization;

namespace AmneziaGeo.Server.Routing.Outbound;

public sealed record OutboundService(int Port, string ServerName, string Pin)
{
    public static OutboundService Default { get; } = new(0, string.Empty, string.Empty);
}

public sealed record OutboundOffer(string Id, string Name, string Transport, string Host, int Port, string Path,
    string ServerName, string Pin, string Credential, bool Compatible, bool? Reached)
{
    [JsonIgnore]
    public OutboundProxyLink WebSocket =>
        new(new UriBuilder("wss", Host, Port, Path).Uri.AbsoluteUri, ServerName, Pin);
}

public sealed record OutboundDiscovery
{
    public OutboundService Service { get; init; } = OutboundService.Default;
    public string? Active { get; init; }
    public DateTimeOffset? CheckedUtc { get; init; }
    public string Fault { get; init; } = string.Empty;
    public IReadOnlyList<OutboundOffer> Offers { get; init; } = [];

    [JsonIgnore]
    public OutboundOffer? Chosen => Active is { Length: > 0 }
        ? Offers.FirstOrDefault(one => one.Id == Active && one.Compatible)
        : null;
}
