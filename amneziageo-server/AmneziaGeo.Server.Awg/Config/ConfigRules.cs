using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Core.Crypto;

namespace AmneziaGeo.Server.Awg.Config;

/// <summary>
/// Shapes the settings of an endpoint have to take.
/// </summary>
public static partial class ConfigRules
{
    /// <summary>
    /// The longest interface name in UTF-8 bytes.
    /// </summary>
    public const int MaxNameLength = 15;

    /// <summary>
    /// The longest address clients reach the endpoint at.
    /// </summary>
    public const int MaxHostLength = 255;

    /// <summary>
    /// The smallest packet size an endpoint gives clients.
    /// </summary>
    public const int MinMtu = 576;

    /// <summary>
    /// Minimum IPv6 link MTU.
    /// </summary>
    public const int Ipv6MinMtu = 1280;

    /// <summary>
    /// The largest packet size an endpoint gives clients.
    /// </summary>
    public const int MaxMtu = 9000;

    /// <summary>
    /// The longest a client waits between empty packets, in seconds.
    /// </summary>
    public const int MaxKeepalive = 65535;

    /// <summary>
    /// The largest junk packet, in bytes.
    /// </summary>
    public const int MaxJunk = 1280;

    /// <summary>
    /// The most junk packets that go before a handshake.
    /// </summary>
    public const int MaxJunkCount = 128;

    /// <summary>
    /// The difference in size that would make an initiation and a response alike.
    /// </summary>
    public const int HandshakeGap = 56;

    /// <summary>
    /// The least junk prepended to every packet under a header protection key, in bytes.
    /// </summary>
    public const int HeaderNonce = 12;

    /// <summary>
    /// The lowest packet type the obfuscation takes, above the four WireGuard holds.
    /// </summary>
    public const int LowestType = 5;

    /// <summary>
    /// The highest packet type the obfuscation takes.
    /// </summary>
    public const uint HighestType = uint.MaxValue;

    /// <summary>
    /// The longest special packet description.
    /// </summary>
    public const int MaxSpecialLength = 8192;

    /// <summary>
    /// The longest path the websocket of an endpoint comes under.
    /// </summary>
    public const int MaxWebSocketPathLength = 64;

    /// <summary>
    /// Returns why the settings of an endpoint are unusable, or null when they hold.
    /// </summary>
    public static ConfigFault? Check(ServerConfig config) =>
        CheckName(config.Name)
        ?? CheckHost(config.Host)
        ?? CheckPort(config.ListenPort)
        ?? CheckServicesPort(config.ServicesPort)
        ?? CheckWebSocketPath(config.WebSocketPath)
        ?? CheckRanges(config.Address, "bad-address", "the interface")
        ?? CheckRanges(config.AllowedIps, "bad-allowed", "the client")
        ?? CheckBlocked(config.Blocked)
        ?? CheckServers(config.Dns)
        ?? CheckMtu(config.Mtu, config.Address)
        ?? CheckKeepalive(config.Keepalive)
        ?? CheckOfflineAfter(config.OfflineAfter, config.Keepalive)
        ?? CheckKey(config.PrivateKey)
        ?? CheckPreshared(config.PresharedKey)
        ?? CheckInbound(config.Inbound)
        ?? CheckAccess(config.InboundAccess)
        ?? CheckObfuscation(config.Obfuscation);

    /// <summary>
    /// The shortest silence after which a device counts as gone, in seconds.
    /// </summary>
    public const int MinOfflineAfter = 10;

    /// <summary>
    /// The longest silence after which a device counts as gone, in seconds.
    /// </summary>
    public const int MaxOfflineAfter = 3600;

    /// <summary>
    /// Returns why the silence after which a device counts as gone is unusable, or null when it holds.
    /// </summary>
    public static ConfigFault? CheckOfflineAfter(int seconds, int keepalive)
    {
        if (seconds is < MinOfflineAfter or > MaxOfflineAfter)
        {
            return Fault("bad-offline-after", $"the silence is outside {MinOfflineAfter} to {MaxOfflineAfter} seconds");
        }

        return keepalive > 0 && seconds < keepalive * 2
            ? Fault("bad-offline-after", "the silence is shorter than two keepalive intervals")
            : null;
    }

    /// <summary>
    /// Returns why the name of an interface is unusable, or null when it holds.
    /// </summary>
    public static ConfigFault? CheckName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Fault("bad-interface-name", "the name is empty");
        }

        if (Encoding.UTF8.GetByteCount(name) > MaxNameLength)
        {
            return Fault("bad-interface-name", $"the name is longer than {MaxNameLength} bytes in UTF-8");
        }

        return name is not "." and not ".." && !name.Any(InterfaceNames.Forbidden)
            ? null
            : Fault(
                "bad-interface-name",
                "the name contains whitespace, control characters or a reserved delimiter");
    }

    /// <summary>
    /// Returns why the ranges kept away from clients are unusable, or null when they hold.
    /// </summary>
    /// <summary>
    /// Returns why what the clients of an endpoint take from the tunnel is unusable, or null when it holds.
    /// </summary>
    public static ConfigFault? CheckAccess(InboundAccessPolicy? policy) =>
        InboundAccessPolicy.Check(policy, inherited: false) is { } message
            ? new ConfigFault("bad-inbound-access", message) : null;

    public static ConfigFault? CheckInbound(ClientInbound inbound) =>
        inbound is ClientInbound.Off or ClientInbound.Server or ClientInbound.Network
            ? null
            : Fault(
                "bad-inbound",
                $"the access to the clients is '{InboundName.Off}', '{InboundName.Server}' or '{InboundName.Network}'");

    public static ConfigFault? CheckBlocked(IReadOnlyList<string> ranges)
    {
        ArgumentNullException.ThrowIfNull(ranges);

        foreach (var range in ranges)
        {
            if (!AwgAllowedIp.TryParse(range, out _))
            {
                return Fault("bad-blocked", $"'{range}' is not an address range");
            }
        }

        return null;
    }

    /// <summary>
    /// Returns why the obfuscation is unusable, or null when it holds.
    /// </summary>
    public static ConfigFault? CheckObfuscation(ObfuscationSettings obfuscation)
    {
        if (obfuscation.Jc is < 0 or > MaxJunkCount)
        {
            return Fault("bad-junk", $"the junk packet count is outside 0 to {MaxJunkCount}");
        }

        if (Outside(obfuscation.Jmin) || Outside(obfuscation.Jmax) || obfuscation.Jmin > obfuscation.Jmax)
        {
            return Fault(
                "bad-junk",
                $"the junk packet size is outside 0 to {MaxJunk}, or the shortest one is above the longest");
        }

        foreach (var size in (int[])[obfuscation.S1, obfuscation.S2, obfuscation.S3, obfuscation.S4])
        {
            if (Outside(size))
            {
                return Fault("bad-junk", $"the junk prepended to a packet is outside 0 to {MaxJunk}");
            }
        }

        if (obfuscation.S1 + HandshakeGap == obfuscation.S2)
        {
            return Fault(
                "bad-junk",
                $"the junk of a response is {HandshakeGap} bytes above the junk of an initiation, which makes the two alike");
        }

        return CheckTypes(obfuscation) ?? CheckSpecials(obfuscation) ?? CheckSpans(obfuscation);
    }

    private static ConfigFault? CheckTypes(ObfuscationSettings obfuscation)
    {
        var headers = new[] { obfuscation.H1, obfuscation.H2, obfuscation.H3, obfuscation.H4 };
        if (headers.Any(string.IsNullOrEmpty))
        {
            var other = obfuscation with { I1 = null, I2 = null, I3 = null, I4 = null, I5 = null };
            return IsPlain(other) ? null : Fault("bad-type", "obfuscation other than signature packets needs all packet types");
        }

        var types = new List<AwgRange>(4);
        foreach (var text in (string[])[obfuscation.H1, obfuscation.H2, obfuscation.H3, obfuscation.H4])
        {
            if (!AwgRange.TryParse(text, out var type))
            {
                return Fault("bad-type", "a packet type is neither a number nor a span of two");
            }

            if (type.Low < LowestType)
            {
                return Fault("bad-type", $"a packet type is outside {LowestType} to {HighestType}");
            }

            types.Add(type);
        }

        return Apart(types) ? null : Fault("bad-type", "two packet types are the same");
    }

    private static ConfigFault? CheckSpans(ObfuscationSettings obfuscation)
    {
        var spans = (string[])
        [
            obfuscation.ContentPaddingAddition,
            obfuscation.RekeyAfterTime,
            obfuscation.RekeyTimeout,
            obfuscation.RejectAfterTime,
            obfuscation.KeepaliveTimeout,
            obfuscation.MaxHandshakeAttempts,
        ];

        foreach (var span in spans)
        {
            if (span.Length > 0 && !AwgRange.TryParse(span, out _))
            {
                return Fault("bad-span", "a timing is neither a number nor a span of two");
            }
        }

        return CheckHeaderKey(obfuscation);
    }

    private static ConfigFault? CheckHeaderKey(ObfuscationSettings obfuscation)
    {
        if (obfuscation.HeaderProtectionKey.Length == 0)
        {
            return null;
        }

        if (!Curve25519.IsKey(obfuscation.HeaderProtectionKey))
        {
            return Fault("bad-header-key", "the header protection key is not 32 bytes in base64");
        }

        return ((int[])[obfuscation.S1, obfuscation.S2, obfuscation.S3, obfuscation.S4]).All(size => size >= HeaderNonce)
            ? null
            : Fault(
                "bad-header-junk",
                $"the header protection key needs the junk prepended to every packet of at least {HeaderNonce} bytes");
    }

    private static bool Apart(IReadOnlyList<AwgRange> types)
    {
        for (var one = 0; one < types.Count; one++)
        {
            for (var other = one + 1; other < types.Count; other++)
            {
                if (types[one].Low <= types[other].High && types[other].Low <= types[one].High)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static ConfigFault? CheckSpecials(ObfuscationSettings obfuscation)
    {
        var specials = (string?[])[obfuscation.I1, obfuscation.I2, obfuscation.I3, obfuscation.I4, obfuscation.I5];

        if (specials.Any(special => special is { Length: > MaxSpecialLength }))
        {
            return Fault("bad-special", $"a special packet description is longer than {MaxSpecialLength} characters");
        }

        return specials.All(CpsPacket.IsValid)
            ? null
            : Fault("bad-special", "a special packet has invalid CPS tags or exceeds the UDP packet limit");
    }

    /// <summary>
    /// Returns why the address clients reach an endpoint at is unusable, or null when it holds.
    /// </summary>
    public static ConfigFault? CheckHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        if (host.Length > MaxHostLength)
        {
            return Fault("bad-host", $"the address is longer than {MaxHostLength} characters");
        }

        return IPAddress.TryParse(host, out _) || HostShape().IsMatch(host)
            ? null
            : Fault("bad-host", $"'{host}' is neither an address nor a host name");
    }

    /// <summary>
    /// Returns why an endpoint that is on lacks the host its clients reach it at, or null when it holds.
    /// </summary>
    public static ConfigFault? CheckReach(ServerConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        return config.IsEnabled && string.IsNullOrWhiteSpace(config.Host)
            ? Fault("host-needed", "an endpoint that is on needs the host its clients reach it at")
            : null;
    }

    private static ConfigFault? CheckPort(int port) =>
        port is > 0 and <= 65535 ? null : Fault("bad-port", "the port is outside 1 to 65535");

    private static ConfigFault? CheckServicesPort(int port) =>
        port is >= 0 and <= 65535 ? null : Fault("bad-services-port", "the port of the services is outside 1 to 65535");

    private static ConfigFault? CheckWebSocketPath(string path) =>
        path.Length <= MaxWebSocketPathLength && path.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_')
            ? null
            : Fault("bad-websocket-path", $"'{path}' is not a path the websocket comes under: one part of letters, digits, '-' and '_'");

    private static ConfigFault? CheckRanges(IReadOnlyList<string> ranges, string code, string owner)
    {
        if (ranges.Count == 0)
        {
            return Fault(code, $"{owner} carries no address range");
        }

        foreach (var range in ranges)
        {
            if (!AwgAllowedIp.TryParse(range, out _))
            {
                return Fault(code, $"'{range}' is not an address range");
            }
        }

        return null;
    }

    private static ConfigFault? CheckServers(IReadOnlyList<string> servers)
    {
        foreach (var server in servers)
        {
            if (!IPAddress.TryParse(server, out _))
            {
                return Fault("bad-dns", $"'{server}' is not a name server address");
            }
        }

        return null;
    }

    /// <summary>
    /// Checks the MTU of an interface.
    /// </summary>
    public static ConfigFault? CheckMtu(int mtu, IReadOnlyList<string> addresses)
    {
        if (mtu == 0)
        {
            return null;
        }

        if (mtu is < MinMtu or > MaxMtu)
        {
            return Fault("bad-mtu", $"the packet size is outside {MinMtu} to {MaxMtu}");
        }

        return mtu < Ipv6MinMtu && HasIpv6Address(addresses)
            ? Fault("bad-ipv6-mtu", $"an interface with IPv6 requires an MTU of at least {Ipv6MinMtu}")
            : null;
    }

    /// <summary>
    /// Checks whether the interface has an IPv6 address.
    /// </summary>
    public static bool HasIpv6Address(IReadOnlyList<string> addresses) =>
        addresses.Any(address => AwgAllowedIp.TryParse(address, out var range) && range.IsSix);

    private static ConfigFault? CheckKeepalive(int keepalive) =>
        keepalive is >= 0 and <= MaxKeepalive
            ? null
            : Fault("bad-keepalive", $"the keepalive is outside 0 to {MaxKeepalive}");

    private static ConfigFault? CheckKey(string? key) =>
        Curve25519.IsKey(key) ? null : Fault("bad-key", "the private key is not 32 bytes in base64");

    private static ConfigFault? CheckPreshared(string? key) =>
        string.IsNullOrEmpty(key) || Curve25519.IsKey(key)
            ? null
            : Fault("bad-preshared", "the preshared key is not 32 bytes in base64");

    /// <summary>
    /// Identifies an endpoint without AmneziaWG parameters.
    /// </summary>
    public static bool IsPlain(ObfuscationSettings shape)
    {
        ArgumentNullException.ThrowIfNull(shape);

        return shape.Jc == 0 && shape.Jmin == 0 && shape.Jmax == 0
            && shape.S1 == 0 && shape.S2 == 0 && shape.S3 == 0 && shape.S4 == 0
            && !shape.RandomTrailers && !shape.DisableCookies
            && new[]
            {
                shape.H1, shape.H2, shape.H3, shape.H4,
                shape.I1, shape.I2, shape.I3, shape.I4, shape.I5,
                shape.HeaderProtectionKey, shape.ContentPaddingAddition,
                shape.RekeyAfterTime, shape.RekeyTimeout, shape.RejectAfterTime,
                shape.KeepaliveTimeout, shape.MaxHandshakeAttempts,
            }.All(string.IsNullOrEmpty);
    }

    private static ConfigFault Fault(string code, string message) => new(code, message);

    private static bool Outside(int size) => size is < 0 or > MaxJunk;

    [GeneratedRegex("^[a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?([.][a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)*$")]
    private static partial Regex HostShape();
}
