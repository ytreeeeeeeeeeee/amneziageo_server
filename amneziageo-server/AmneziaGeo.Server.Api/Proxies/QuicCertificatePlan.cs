using System.Net;
using System.Security.Cryptography.X509Certificates;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Core.Proxy;
using AmneziaGeo.Server.Routing.Udp;

namespace AmneziaGeo.Server.Api.Proxies;

internal sealed record QuicCertificateSource(string ChainPath, string KeyPath, byte[] Leaf)
{
    internal static QuicCertificateSource Of(string chain, string key, X509Certificate2 certificate) =>
        new(Path.GetFullPath(chain), Path.GetFullPath(key.Length > 0 ? key : chain), certificate.RawData);
}

internal sealed record QuicCertificateAddress(string? Address, QuicCertificateSource? Default,
    IReadOnlyDictionary<string, QuicCertificateSource?> Names);

internal sealed record QuicCertificatePlan(int Version, bool Relayed, IReadOnlyList<QuicCertificateAddress> Addresses)
{
    internal QuicCertificateSource? Startup => Addresses.SelectMany(one => one.Names.Values.Prepend(one.Default))
        .FirstOrDefault(one => one is not null);

    internal static QuicCertificatePlan Create(int port, IReadOnlyList<ProxyServiceEntry> entries,
        IReadOnlyList<CertificateAssignment> assignments, UdpPorts? relay, ILogger logger)
    {
        var assigned = assignments.ToDictionary(one => one.Binding, one => one.Files is { } files && one.Certificate is { } loaded
            ? QuicCertificateSource.Of(files.ChainPath, files.KeyPath, loaded.Certificate) : null);
        var selector = new CertificateBindings(assigned.Keys);
        var legacy = entries.Select(entry => (Name: Name(entry.ServerName, entry.Host), Source: Legacy(entry, logger)))
            .Where(item => item.Source is not null).ToArray();
        var legacyNames = legacy.Where(one => one.Name.Length > 0).GroupBy(one => one.Name)
            .ToDictionary(group => group.Key, group => Common(group.Select(one => one.Source!)));
        var legacyDefault = legacy.FirstOrDefault().Source;
        var namesByAddress = assigned.Where(one => one.Key.ServerName.Length > 0)
            .ToLookup(one => one.Key.Address);
        foreach (var binding in namesByAddress["*"])
        {
            legacyNames[binding.Key.ServerName] = binding.Value;
        }

        var addresses = assigned.Keys.Select(one => one.Address).Distinct().Where(one => one != "*").Order(StringComparer.Ordinal);
        var fallback = new QuicCertificateAddress(null, Default(null), legacyNames);
        var listeners = addresses.Select(ForAddress).Prepend(fallback).ToArray();
        if (listeners.Select(one => one.Address).Distinct(StringComparer.Ordinal).Count() != listeners.Length)
        {
            throw new InvalidDataException("Two QUIC assignments use the same local listener address.");
        }

        return new QuicCertificatePlan(1, relay is not null, listeners);

        QuicCertificateSource? Default(IPAddress? address) => selector.PickDefault(TlsTransport.Udp, address, port) is { } binding
            ? assigned[binding] : legacyDefault;

        QuicCertificateAddress ForAddress(string text)
        {
            var address = IPAddress.Parse(text);
            var listener = relay is null ? new IPAddress(address.GetAddressBytes()).ToString()
                : relay.QuicRelayAddress(address)?.ToString() ?? throw new InvalidDataException("There is no QUIC relay for the assigned address.");
            var names = namesByAddress[text].ToDictionary(one => one.Key.ServerName, one => one.Value, StringComparer.Ordinal);
            return new QuicCertificateAddress(listener, Default(address), names);
        }
    }

    internal static string Name(string serverName, string host) =>
        ProxyTargetRules.TryHost(serverName.Length > 0 ? serverName : host, out var name) && !IPAddress.TryParse(name, out _)
            ? name.TrimEnd('.').ToLowerInvariant() : string.Empty;

    private static QuicCertificateSource? Legacy(ProxyServiceEntry entry, ILogger logger)
    {
        if (ProxySecurity.Check(ProxySecurity.Of(entry), logger: logger) is not null)
        {
            return null;
        }

        var path = entry.Certificate;
        var key = entry.CertificateKey.Length > 0 ? entry.CertificateKey : path;
        using var leaf = X509Certificate2.CreateFromPem(WebCertificate.Read(path), WebCertificate.Read(key));
        return QuicCertificateSource.Of(path, key, leaf);
    }

    private static QuicCertificateSource? Common(IEnumerable<QuicCertificateSource> sources)
    {
        var values = sources.ToArray();
        var first = values[0];
        return values.All(one => first.Leaf.AsSpan().SequenceEqual(one.Leaf)) ? first : null;
    }
}
