using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record FederationRole(string Role, string Direction,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Profiles = null);

internal sealed record FederationOffer(Guid ServerId, DateTimeOffset ExpiresAt, FederationRole[] Roles);

internal sealed record FederationPeerAnswer(Guid ServerId, string Address, DateTimeOffset PairedAt, FederationRole[] Roles,
    FederationExchangeAnswer Exchange, FederationPeerPolicy Policy)
{
    public FederationServiceResult[] Services { get; init; } = [];

    public FederationLinkState Link { get; init; } = new(true, "pending", null);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FederationUpdateComparison[]? UpdateComparison { get; init; }
}

internal sealed record FederationInvitationRequest(string? Address, FederationRole[]? Roles);

internal sealed record FederationInspectRequest(string? Invitation);

internal sealed record FederationPairRequest(string? Invitation, string? Address, FederationRole[]? Roles);

internal sealed record FederationAcceptRequest(Guid ServerId, Guid IssuerId, string? Address, FederationRole[]? Roles,
    string? PublicKey = null, string[]? Installed = null);

internal sealed record FederationReceipt(Guid ServerId, string? PublicKey = null);

internal sealed record FederationInvitationLink(int Version, Guid ServerId, string Address, string Token);

internal static class FederationProtocol
{
    internal const int MaxBodyBytes = 16 * 1024;
    internal const int MaxSyncBytes = 64 * 1024;
    private const string Prefix = "ageo-link:";
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    internal static string Encode(FederationInvitationLink link) =>
        Prefix + Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(link, Json));

    internal static FederationInvitationLink? Decode(string? text)
    {
        var trimmed = text?.Trim();
        if (trimmed is not { Length: > 10 and <= 4096 } || !trimmed.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var link = JsonSerializer.Deserialize<FederationInvitationLink>(
                Base64Url.DecodeFromChars(trimmed.AsSpan(Prefix.Length)), Json);
            return link is { Version: 1 } && link.ServerId != Guid.Empty && ValidToken(link.Token)
                && Address(link.Address) is not null ? link : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    internal static bool ValidToken(string? token) => token is { Length: 43 }
        && token.All(one => char.IsAsciiLetterOrDigit(one) || one is '_' or '-');

    internal static Uri? Address(string? input)
    {
        if (input is not { Length: > 0 and <= 512 })
        {
            return null;
        }

        var trimmed = input.Trim();
        if (!trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || trimmed.Any(one => char.IsControl(one) || char.IsWhiteSpace(one) || one is '\\' or '@' or '?' or '#' or '%')
            || !Uri.TryCreate(trimmed, UriKind.Absolute, out var address)
            || address.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            || address.Port == 0)
        {
            return null;
        }

        var path = trimmed.IndexOf('/', "https://".Length);
        if (path >= 0 && (trimmed[path..].Split('/').Any(one => one is "." or "..")
            || trimmed[path..].Any(one => !char.IsAsciiLetterOrDigit(one) && one is not ('/' or '-' or '_' or '.'))))
        {
            return null;
        }

        return new Uri(address.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
    }

    internal static bool Known(string role) => role is "amnezia" or "updates" or "subscriptions" or "proxy";

    internal static FederationRole[] Offered(FederationRole[] offered, string[] installed) =>
        [.. offered.Where(role => installed.Contains(role.Role, StringComparer.Ordinal) || role.Direction != "send")
            .Select(role => installed.Contains(role.Role, StringComparer.Ordinal) ? role : role with { Direction = "receive" })];

    internal static FederationRole[] Negotiate(FederationRole[] roles, string[] installed) =>
        [.. roles.Select(role => role with
        {
            Profiles = role.Role is "subscriptions" or "amnezia" ? installed.Contains(role.Role, StringComparer.Ordinal) : null,
        })];

    internal static FederationRole[]? Normalize(FederationRole[]? roles)
    {
        if (roles is not { Length: > 0 and <= 4 }
            || roles.Any(one => one is null || !Known(one.Role)
                || one.Direction is not ("send" or "receive" or "both"))
            || roles.Select(one => one.Role).Distinct(StringComparer.Ordinal).Count() != roles.Length)
        {
            return null;
        }

        return [.. roles.OrderBy(one => one.Role, StringComparer.Ordinal).Select(one => one with { Profiles = null })];
    }

    internal static FederationRole[] Invert(FederationRole[] roles) =>
        [.. roles.Select(one => one with { Direction = one.Direction switch
        {
            "send" => "receive",
            "receive" => "send",
            _ => "both",
        } })];

    internal static bool Fits(FederationRole[] roles, FederationRole[] scope) =>
        roles.All(one => scope.Any(offered => offered.Role == one.Role
            && (offered.Direction == one.Direction || offered.Direction == "both")));
}
