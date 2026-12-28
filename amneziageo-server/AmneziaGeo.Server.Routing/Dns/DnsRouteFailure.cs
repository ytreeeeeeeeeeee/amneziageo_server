using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Routing.Outbound;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Routing.Dns;

public sealed record DnsFailureSource(string Kind, long? Id, string Name);

public sealed record DnsRouteFailure(
    string Key,
    DnsFailureSource Source,
    string? Outbound,
    IReadOnlyList<string> Servers,
    string Detail,
    string Severity,
    Guid? JournalReference)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; init; }
}

internal sealed record DnsRouteQuestion(string Name, IPAddress? Client, string? Inbound, long? Rule)
{
    internal AddressFamily? Family { get; init; }

    internal bool Applied { get; init; }

    internal long? Criterion { get; init; }
}

internal sealed class DnsPath(
    RoutePlan plan,
    DnsRouteQuestion question,
    DnsFailureSource source,
    OutboundConfig? outbound,
    IReadOnlyList<string> servers,
    string? fault,
    string? target)
{
    internal RoutePlan Plan { get; } = plan;
    internal DnsRouteQuestion Question { get; } = question;
    internal string? Outbound { get; } = outbound?.Name;
    internal string? Fault { get; } = fault;

    private string[] Servers { get; } = [.. servers.Select(one => DnsRules.Server(one, out var address) ? address.ToString() : one)];

    internal string Key => FormattableString.Invariant(
        $"{source.Kind}:{source.Id}:{source.Name}\n{outbound?.Id}:{outbound?.Mark}:{outbound?.Name}:{outbound?.InterfaceName}\n{(outbound as AwgOutboundConfig)?.Host}:{(outbound as AwgOutboundConfig)?.Port}\n{outbound?.UsesProxy}:{outbound?.ActiveProxy}:{outbound?.ProxyId}\n{string.Join('\n', (outbound as AwgOutboundConfig)?.Address ?? [])}\n{string.Join('\n', Servers)}\n{Fault}:{target}");

    internal DnsRouteFailure Failure(string detail, string severity, Guid? reference) =>
        new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key))), source, Outbound, Servers, detail,
            severity, reference)
        {
            Code = Fault,
        };
}
