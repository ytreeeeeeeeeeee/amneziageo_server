using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Updates;

namespace AmneziaGeo.Server.Api.Federation;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FederationCatalog(string Role, bool Available, FederationCatalogItem[] Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PublishToClients = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ServicePort = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ServicePath = null)
{
    internal bool LinkedOnly { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FederationCatalogItem(
    string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Address = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Port = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Version = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Channel = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Platform = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Architecture = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Sha256 = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Bytes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Transport = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? RequiresAuth = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? TargetHashes = null);

internal static class FederationCatalogContract
{
    internal const int MaxItems = 24;

    internal static bool Valid(FederationCatalog[]? catalogs) => catalogs is { Length: <= 4 }
        && catalogs.All(ValidRole)
        && catalogs.Select(catalog => catalog.Role).Distinct(StringComparer.Ordinal).Count() == catalogs.Length;

    private static bool ValidRole(FederationCatalog? catalog) => catalog is not null
        && FederationProtocol.Known(catalog.Role)
        && (catalog.ServicePort is null || catalog.Role == "updates" && Port(catalog.ServicePort))
        && (catalog.ServicePath is null || catalog.Role == "updates" && catalog.ServicePath.Length <= 256
            && catalog.ServicePath.All(value => char.IsAsciiLetterOrDigit(value) || value is '/' or '-' or '_'))
        && catalog.Items is { Length: <= MaxItems }
        && (catalog.Available || catalog.Items.Length == 0)
        && (catalog.Role != "subscriptions" || catalog.Items.Length <= 1)
        && catalog.Items.All(item => ValidItem(catalog.Role, item))
        && catalog.Items.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() == catalog.Items.Length;

    private static bool ValidItem(string role, FederationCatalogItem? item)
    {
        if (item?.Id is not { Length: > 0 and <= 128 })
        {
            return false;
        }

        if (item.TargetHashes is { } targets && (role != "proxy" || targets.Length > 64
            || targets.Any(value => value != "*" && !FileDigest(value))))
        {
            return false;
        }

        if (role == "proxy" ? item.Transport is not ("websocket" or "http" or "xhttp" or "quic") || item.RequiresAuth is null
            : item.Transport is not null || item.RequiresAuth is not null)
        {
            return false;
        }

        if (role == "updates")
        {
            var separator = item.Id.IndexOf(':', StringComparison.Ordinal);
            return item.Address is null && item.Port is null && separator > 0
                && ReleaseTag.TryParse(item.Id[..separator], out var tag) && tag.ToString() == item.Id[..separator]
                && item.Channel == tag.Channel && item.Version == tag.Version.ToString()
                && ReleaseSlots.Find(tag.Version, item.Id[(separator + 1)..]) is { IsPatch: false } slot
                && item.Platform == slot.Platform && item.Architecture == slot.Arch
                && FileDigest(item.Sha256) && FileBytes(item.Bytes);
        }

        var metadata = item.Version is null && item.Channel is null && item.Platform is null
            && item.Architecture is null && item.Sha256 is null && item.Bytes is null;
        return metadata && (role is "amnezia" or "proxy"
            ? long.TryParse(item.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                && id > 0 && id.ToString(CultureInfo.InvariantCulture) == item.Id
                && Host(item.Address) is { } host && host == item.Address && Port(item.Port)
            : item.Id == "service" && item.Address is null && (item.Port is null || Port(item.Port)));
    }

    internal static bool FileDigest(string? sha256) => sha256 is { Length: 64 } && sha256.All(Uri.IsHexDigit);

    internal static bool FileBytes(long? bytes) => bytes is > 0 and <= ReleaseStore.MaxFileBytes;

    internal static bool Port(int? port) => port is > 0 and <= 65535;

    internal static string? Host(string? host)
    {
        if (string.IsNullOrEmpty(host) || host.Contains('%', StringComparison.Ordinal)
            || ConfigRules.CheckHost(host) is not null)
        {
            return null;
        }

        if (IPAddress.TryParse(host, out var address))
        {
            var normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
            var usable = normalized.AddressFamily == AddressFamily.InterNetwork
                ? normalized.GetAddressBytes()[0] is > 0 and < 224
                : !normalized.Equals(IPAddress.IPv6Any) && !normalized.IsIPv6LinkLocal && !normalized.IsIPv6Multicast;
            return usable && !IPAddress.IsLoopback(normalized) ? normalized.ToString() : null;
        }

        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            ? null : host.ToLowerInvariant();
    }
}
