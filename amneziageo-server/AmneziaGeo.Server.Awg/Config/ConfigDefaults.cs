using System.Security.Cryptography;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Core.Crypto;

namespace AmneziaGeo.Server.Awg.Config;

/// <summary>
/// The values a new endpoint starts with.
/// </summary>
public static class ConfigDefaults
{
    /// <summary>
    /// The port a new endpoint takes packets on.
    /// </summary>
    public const int ListenPort = 51820;

    /// <summary>
    /// The packet size a new endpoint gives clients.
    /// </summary>
    public const int Mtu = 1420;

    /// <summary>
    /// The packet size a new endpoint gives clients while the header protection key hides the packet header.
    /// </summary>
    public const int ProtectedMtu = 1400;

    /// <summary>
    /// The most junk a fresh obfuscation prepends to a transport packet.
    /// </summary>
    public const int MaxTransportJunk = 20;

    /// <summary>
    /// How often a client of a new endpoint holds the path open, in seconds.
    /// </summary>
    public const int Keepalive = 25;

    /// <summary>
    /// The range a new endpoint carries on its interface.
    /// </summary>
    public const string Subnet = "10.8.0.1/24";

    /// <summary>
    /// The name servers a new endpoint gives clients.
    /// </summary>
    public static readonly string[] Dns = ["1.1.1.1", "1.0.0.1"];

    /// <summary>
    /// The ranges a client of a new endpoint routes into the tunnel.
    /// </summary>
    public static readonly string[] AllowedIps = ["0.0.0.0/0", "::/0"];

    /// <summary>
    /// The ranges a new endpoint keeps its clients out of.
    /// </summary>
    public static readonly string[] Blocked =
        ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "fc00::/7", "fe80::/10"];

    /// <summary>
    /// How long a device of a new endpoint stays silent before it counts as gone, in seconds.
    /// </summary>
    public const int OfflineAfter = 60;

    /// <summary>
    /// The highest packet type a fresh obfuscation draws.
    /// </summary>
    public const int HighestFreshType = int.MaxValue;

    /// <summary>
    /// How many letters and digits the path of the websocket of a new endpoint takes.
    /// </summary>
    public const int PathLength = 16;

    private const string PathLetters = "abcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>
    /// Returns an endpoint with a key pair and obfuscation of its own.
    /// </summary>
    public static ServerConfig Fresh(string name)
    {
        var pair = Curve25519.Create();
        var obfuscation = Obfuscation();

        return new ServerConfig
        {
            Name = name,
            ListenPort = ListenPort,
            Address = [Subnet],
            Dns = [.. Dns],
            AllowedIps = [.. AllowedIps],
            Mtu = obfuscation.HeaderProtectionKey.Length > 0 ? ProtectedMtu : Mtu,
            Keepalive = Keepalive,
            OfflineAfter = OfflineAfter,
            IsEnabled = true,
            Nat = true,
            Blocked = [.. Blocked],
            WebSocketPath = WebSocketPath(),
            PrivateKey = pair.PrivateKey,
            PublicKey = pair.PublicKey,
            Obfuscation = obfuscation,
            CpsProfile = QuicSignature.Profile,
        };
    }

    /// <summary>
    /// Returns a path for the websocket of a new endpoint that is not guessed.
    /// </summary>
    public static string WebSocketPath() => RandomNumberGenerator.GetString(PathLetters, PathLength);

    /// <summary>
    /// Returns obfuscation another endpoint is unlikely to repeat.
    /// </summary>
    public static ObfuscationSettings Obfuscation()
    {
        var first = RandomNumberGenerator.GetInt32(15, 150);
        var types = Types();

        return new ObfuscationSettings
        {
            Jc = 1,
            Jmin = 50,
            Jmax = 1000,
            S1 = first,
            S2 = Second(first),
            S3 = RandomNumberGenerator.GetInt32(15, 150),
            S4 = RandomNumberGenerator.GetInt32(ConfigRules.HeaderNonce, MaxTransportJunk + 1),
            H1 = types[0],
            H2 = types[1],
            H3 = types[2],
            H4 = types[3],
            I1 = QuicSignature.Create(),
            HeaderProtectionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(Curve25519.KeySize)),
            ContentPaddingAddition = "0",
            RekeyAfterTime = "120",
            RekeyTimeout = "5",
            RejectAfterTime = "180",
            KeepaliveTimeout = "10",
            MaxHandshakeAttempts = "18",
            RandomTrailers = true,
            DisableCookies = true,
        };
    }

    /// <summary>
    /// Returns the standard WireGuard settings.
    /// </summary>
    public static ObfuscationSettings Plain() => new();

    private static int Second(int first)
    {
        var second = RandomNumberGenerator.GetInt32(15, 150);

        return second == first + ConfigRules.HandshakeGap ? second + 1 : second;
    }

    private static string[] Types()
    {
        var types = new List<AwgRange>(4);
        while (types.Count < 4)
        {
            var span = RandomNumberGenerator.GetInt32(1, 10);
            var low = RandomNumberGenerator.GetInt32(ConfigRules.LowestType, HighestFreshType - span);
            var type = new AwgRange((uint)low, (uint)(low + span));

            if (types.All(one => one.High < type.Low || one.Low > type.High))
            {
                types.Add(type);
            }
        }

        return [.. types.Select(one => one.ToString())];
    }
}
