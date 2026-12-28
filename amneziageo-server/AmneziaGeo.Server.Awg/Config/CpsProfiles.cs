using System.Text;

namespace AmneziaGeo.Server.Awg.Config;

/// <summary>
/// Describes the first signature packet of an AmneziaWG profile.
/// </summary>
public static class CpsProfiles
{
    // DNS A question for example.org with a per-packet transaction ID.
    private const string Dns = "<r 2><b 0x01000001000000000000076578616d706c65036f72670000010001>";

    // STUN Binding request with a 96-bit transaction ID.
    private const string Stun = "<b 0x000100002112a442><r 12>";

    private static readonly string Sip =
        Literal("OPTIONS sip:example.org SIP/2.0\r\nVia: SIP/2.0/UDP client.example.org;branch=z9hG4bK")
        + "<rc 16>"
        + Literal("\r\nMax-Forwards: 70\r\nTo: <sip:example.org>\r\nFrom: <sip:user@example.org>;tag=")
        + "<rc 12>"
        + Literal("\r\nCall-ID: ")
        + "<rc 24>"
        + Literal("@client.example.org\r\nCSeq: 1 OPTIONS\r\nContent-Length: 0\r\n\r\n");

    /// <summary>
    /// Builds the selected signature without changing other interface settings.
    /// </summary>
    public static string? Create(string profile) =>
        profile == QuicSignature.Profile ? QuicSignature.Create() : Template(profile);

    /// <summary>
    /// Checks the declared profile against its saved packet.
    /// </summary>
    public static bool Matches(string? profile, string? packet) =>
        !string.IsNullOrWhiteSpace(packet) && (profile == QuicSignature.Profile || Template(profile) == packet);

    private static string? Template(string? profile) => profile switch
    {
        "stun" => Stun,
        "sip" => Sip,
        "dns" => Dns,
        _ => null,
    };

    private static string Literal(string value)
    {
        var bytes = Encoding.ASCII.GetBytes(value);
        return "<b 0x" + Convert.ToHexStringLower(bytes) + ">";
    }
}
