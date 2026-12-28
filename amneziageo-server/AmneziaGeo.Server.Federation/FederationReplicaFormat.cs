using System.Buffers.Binary;
using System.Buffers.Text;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Subscriptions;

internal static class FederationReplicaFormat
{
    private const int MaxLinkDocumentLength = 2 * 1024 * 1024;
    private const string LinkScheme = "vpn://";

    private static readonly HashSet<string> InterfaceFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "PrivateKey", "Address", "DNS", "MTU", "Jc", "Jmin", "Jmax", "S1", "S2", "S3", "S4", "H1", "H2", "H3", "H4",
        "I1", "I2", "I3", "I4", "I5", "HeaderProtectionKey", "ContentPaddingAddition", "RekeyAfterTime", "RekeyTimeout",
        "RejectAfterTime", "KeepaliveTimeout", "MaxHandshakeAttempts", "RandomTrailers", "DisableCookies",
    };

    private static readonly HashSet<string> PeerFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "PublicKey", "PresharedKey", "AllowedIPs", "Endpoint", "PersistentKeepalive",
    };
    private static readonly JsonDocumentOptions DocumentOptions = new() { AllowDuplicateProperties = false };

    internal static bool EligibleHost(string host) =>
        !string.IsNullOrWhiteSpace(host) && ConfigRules.CheckHost(host) is null;

    internal static bool ValidBody(string? body) => Links(body, null) is not null;

    internal static string? Link(string? body) => Links(body, null) is [var link] ? link : null;

    internal static string[]? Links(string? body, long[]? memberIds)
    {
        if (Decode(body) is not { } links || (memberIds is null && links.Length != 1)
            || (memberIds is not null && (memberIds.Length != links.Length
                || memberIds.Any(id => id <= 0) || memberIds.Distinct().Count() != links.Length)))
        {
            return null;
        }

        var budget = MaxLinkDocumentLength;
        foreach (var link in links)
        {
            if (!ReadLink(link, ref budget, null, out _))
            {
                return null;
            }
        }

        return links;
    }

    internal static FederationPublicProfile? PublicProfile(long memberId, string link)
    {
        if (link.Length is <= 6 or > FederationReplicaSync.MaxDocumentBytes
            || !link.StartsWith(LinkScheme, StringComparison.Ordinal) || !Base64Url.IsValid(link.AsSpan(LinkScheme.Length)))
        {
            return null;
        }

        var budget = MaxLinkDocumentLength;
        return ReadLink(link, ref budget, memberId, out var profile) ? profile : null;
    }

    private static bool ReadLink(string link, ref int budget, long? memberId, out FederationPublicProfile? profile)
    {
        profile = null;
        try
        {
            var packed = Base64Url.DecodeFromChars(link.AsSpan(LinkScheme.Length));
            if (packed.Length <= sizeof(int))
            {
                return false;
            }

            var length = BinaryPrimitives.ReadInt32BigEndian(packed);
            if (length <= 0 || length > budget)
            {
                return false;
            }

            budget -= length;
            using var input = new MemoryStream(packed, sizeof(int), packed.Length - sizeof(int), writable: false);
            using var archive = new ZLibStream(input, CompressionMode.Decompress);
            var text = new byte[length];
            try
            {
                archive.ReadExactly(text);
                if (archive.ReadByte() != -1)
                {
                    return false;
                }

                using var document = JsonDocument.Parse(text, DocumentOptions);
                return ReadDocument(document.RootElement, memberId, out profile);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(text);
            }
        }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException or JsonException)
        {
            return false;
        }
    }

    private static string[]? Decode(string? body)
    {
        if (body is not { Length: > 0 and <= FederationReplicaSync.MaxDocumentBytes })
        {
            return null;
        }

        var buffer = new byte[body.Length / 4 * 3];
        try
        {
            if (!Convert.TryFromBase64String(body, buffer, out var length)
                || Convert.ToBase64String(buffer, 0, length) != body)
            {
                return null;
            }

            var links = Encoding.ASCII.GetString(buffer, 0, length).Split('\n', FederationStore.MaxReplicaMembers + 1);
            return links.Length <= FederationStore.MaxReplicaMembers
                && links.All(link => link.Length > LinkScheme.Length
                    && link.StartsWith(LinkScheme, StringComparison.Ordinal) && !link.Any(char.IsWhiteSpace)
                    && Base64Url.IsValid(link.AsSpan(LinkScheme.Length)))
                    ? links : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    private static bool ReadDocument(JsonElement document, long? memberId, out FederationPublicProfile? profile)
    {
        profile = null;
        var container = Text(document, "defaultContainer");
        var protocol = container switch
        {
            "amnezia-awg" => "awg",
            "amnezia-wireguard" => "wireguard",
            _ => null,
        };
        if (protocol is null || !document.TryGetProperty("containers", out var containers)
            || containers.ValueKind != JsonValueKind.Array || containers.GetArrayLength() != 1
            || Text(containers[0], "container") != container
            || !containers[0].TryGetProperty(protocol, out var settings)
            || Text(settings, "last_config") is not { Length: > 0 } json)
        {
            return false;
        }

        using var last = JsonDocument.Parse(json, DocumentOptions);
        var host = Text(last.RootElement, "hostName");
        if (host is null || host != Text(document, "hostName") || !EligibleHost(host)
            || !last.RootElement.TryGetProperty("port", out var port) || port.ValueKind != JsonValueKind.Number
            || !port.TryGetInt32(out var number) || number is <= 0 or > 65535
            || Text(last.RootElement, "config") is not { Length: > 0 } config || !ValidText(config))
        {
            return false;
        }

        var head = ConfigLines.Head(config);
        var peers = ConfigLines.Blocks(config);
        var key = ConfigLines.Value(head, "PrivateKey");
        var serverKey = Text(last.RootElement, "server_pub_key");
        if (!Curve25519.IsKey(key) || key != Text(last.RootElement, "client_priv_key") || peers.Count != 1
            || serverKey is null || !Curve25519.IsKey(serverKey)
            || ConfigLines.Value(peers[0].Values, "PublicKey") != serverKey)
        {
            return false;
        }

        if (memberId is not { } id)
        {
            return true;
        }

        var peer = peers[0].Values;
        if (serverKey == key || serverKey == ConfigLines.Value(peer, "PresharedKey")
            || serverKey == ConfigLines.Value(head, "HeaderProtectionKey"))
        {
            return false;
        }

        var privateKey = Curve25519.Bytes(key);
        try
        {
            var clientKey = Convert.ToBase64String(Curve25519.PublicOf(privateKey));
            profile = FederationPublicProfile.Create(id, clientKey, serverKey, host, number,
                ConfigLines.Parts(ConfigLines.Value(head, "Address")), ConfigLines.Parts(ConfigLines.Value(peer, "AllowedIPs")),
                ConfigLines.Parts(ConfigLines.Value(head, "DNS")), ConfigLines.Number(head, "MTU", 0),
                ConfigLines.Number(peer, "PersistentKeepalive", 0));
            return profile is not null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
        }
    }

    private static bool ValidText(string config)
    {
        if (config.Contains('\0'))
        {
            return false;
        }

        var fields = default(HashSet<string>);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in config.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.StartsWith('#'))
            {
                continue;
            }

            if (fields is null && raw.Equals("[Interface]", StringComparison.OrdinalIgnoreCase))
            {
                fields = InterfaceFields;
                continue;
            }

            if (fields == InterfaceFields && raw.Equals("[Peer]", StringComparison.OrdinalIgnoreCase))
            {
                fields = PeerFields;
                continue;
            }

            var equals = raw.IndexOf('=');
            if (fields is null || equals <= 0)
            {
                return false;
            }

            var key = raw[..equals].Trim();
            if (!fields.Contains(key) || !keys.Add(key))
            {
                return false;
            }
        }

        return fields == PeerFields;
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
