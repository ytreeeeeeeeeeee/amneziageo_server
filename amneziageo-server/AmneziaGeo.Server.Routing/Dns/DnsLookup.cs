using System.Buffers.Binary;
using System.Globalization;
using System.Net;

namespace AmneziaGeo.Server.Routing.Dns;

/// <summary>
/// Asks a name server about one name.
/// </summary>
public static class DnsLookup
{
    private static readonly DnsRecordType[] Kinds = [DnsRecordType.A, DnsRecordType.Aaaa];

    /// <summary>
    /// Returns the addresses a name answered with, none when nobody answered.
    /// </summary>
    public static async Task<IReadOnlyList<IPAddress>> AskAsync(IDnsUpstream upstream, string name, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(upstream);
        ArgumentNullException.ThrowIfNull(name);

        if (Ascii(name) is not { } ascii)
        {
            return [];
        }

        var found = new List<IPAddress>();
        foreach (var kind in Kinds)
        {
            var addresses = await AskFamilyAsync(upstream, ascii, kind, ct).ConfigureAwait(false);
            if (addresses is not null)
            {
                found.AddRange(addresses);
            }
        }

        return found;
    }

    // Returns null for a failed query and an empty array for a negative answer.
    internal static async Task<IPAddress[]?> AskFamilyAsync(
        IDnsUpstream upstream, string ascii, DnsRecordType kind, CancellationToken ct)
    {
        var message = await AskRecordsAsync(upstream, ascii, kind, ct).ConfigureAwait(false);
        if (message is null)
        {
            return null;
        }

        return message.Code == 3 ? [] : [.. message.Answers
            .Where(record => record.Type == kind)
            .Select(record => record.Address)
            .OfType<IPAddress>()];
    }

    internal static async Task<DnsMessage?> AskRecordsAsync(
        IDnsUpstream upstream, string ascii, DnsRecordType kind, CancellationToken ct)
    {
        var id = DnsQuestion.Id();
        var answer = await upstream.AskAsync(DnsQuestion.Packet(ascii, kind, id), false, ct).ConfigureAwait(false);
        if (answer is null || DnsMessage.Read(answer) is not { IsResponse: true, Code: 0 or 3 } message
            || message.Id != id || message.Type != kind || (answer[2] & 0x02) != 0
            || message.Answers.Count != BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(6))
            || !string.Equals(message.Question, ascii, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return message;
    }

    internal static string? Ascii(string name)
    {
        try
        {
            return new IdnMapping().GetAscii(name.Trim('.'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
