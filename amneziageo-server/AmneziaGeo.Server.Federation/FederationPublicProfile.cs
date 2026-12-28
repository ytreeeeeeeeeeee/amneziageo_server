using System.Net;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Core.Crypto;

namespace AmneziaGeo.Server.Api.Federation;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FederationPublicProfile(
    long MemberId,
    string ClientPublicKey,
    string ServerPublicKey,
    string Host,
    int Port,
    string[] Addresses,
    string[] AllowedIps,
    string[] Dns,
    int Mtu,
    int Keepalive)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FederationSignedMessage? Proof { get; init; }

    internal static FederationPublicProfile? FromLink(long memberId, string link) =>
        FederationReplicaFormat.PublicProfile(memberId, link);

    internal static FederationPublicProfile? Create(long memberId, string clientKey, string serverKey, string host, int port,
        IReadOnlyList<string> addresses, IReadOnlyList<string> allowedIps, IReadOnlyList<string> dns, int mtu, int keepalive)
    {
        if (FederationCatalogContract.Host(host) is not { } address || !Keys(clientKey, serverKey)
            || NetworkList(addresses, 64) is not { } assigned || NetworkList(allowedIps, 8192) is not { } allowed)
        {
            return null;
        }

        var servers = dns.Select(PlainAddress).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        var profile = new FederationPublicProfile(memberId, clientKey, serverKey, address, port, assigned, allowed,
            servers, mtu, keepalive);
        return profile.Valid() ? profile : null;
    }

    internal bool Valid() => MemberId > 0 && Keys(ClientPublicKey, ServerPublicKey)
        && FederationCatalogContract.Host(Host) is { } host && host == Host && FederationCatalogContract.Port(Port)
        && Addresses is { Length: > 0 and <= 64 } && Addresses.All(IsCanonicalNetwork)
        && AllowedIps is { Length: <= 8192 } && AllowedIps.All(IsCanonicalNetwork)
        && Dns is { Length: <= 64 } && Dns.All(address => PlainAddress(address) == address && address is not null)
        && Mtu is >= 0 and <= 65535 && Keepalive is >= 0 and <= 65535;

    private static bool Keys(string? clientKey, string? serverKey) =>
        Curve25519.IsKey(clientKey) && Curve25519.IsKey(serverKey);

    private static bool IsCanonicalNetwork(string network) => Network(network) is { } canonical && canonical == network;

    private static string[]? NetworkList(IReadOnlyList<string> source, int limit)
    {
        if (source.Count > limit)
        {
            return null;
        }

        var parsed = new List<string>(source.Count);
        foreach (var item in source)
        {
            if (Network(item) is not { } network)
            {
                return null;
            }

            parsed.Add(network);
        }

        return [.. parsed.Distinct(StringComparer.Ordinal)];
    }

    private static string? Network(string? text) =>
        text is { Length: > 0 and <= 64 } && !text.Contains('%', StringComparison.Ordinal)
        && AwgAllowedIp.TryParse(text, out var address) ? address.ToString() : null;

    private static string? PlainAddress(string? text) =>
        text is { Length: > 0 and <= 64 } && !text.Contains('%', StringComparison.Ordinal)
        && IPAddress.TryParse(text, out var address) ? address.ToString() : null;
}
