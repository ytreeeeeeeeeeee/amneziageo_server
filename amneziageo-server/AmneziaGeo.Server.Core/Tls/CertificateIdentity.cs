using System.Diagnostics.CodeAnalysis;
using System.Net;
using AmneziaGeo.Server.Core.Proxy;

namespace AmneziaGeo.Server.Core.Tls;

/// <summary>
/// Normalizes TLS certificate identities.
/// </summary>
internal static class CertificateIdentity
{
    /// <summary>
    /// Normalizes a DNS name or unscoped IP for a certificate.
    /// </summary>
    public static string Normalize(string identity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);

        if (TryAddress(identity, out var address))
        {
            return new IPAddress(address.GetAddressBytes()).ToString();
        }

        return TryDnsName(identity, out var host)
            ? host
            : throw new ArgumentException("The address is neither a DNS name nor an IP address.", nameof(identity));
    }

    /// <summary>
    /// Normalizes a DNS name.
    /// </summary>
    public static bool TryDnsName(string? value, out string name) =>
        ProxyTargetRules.TryHost(value, out name) && !IPAddress.TryParse(name, out _);

    /// <summary>
    /// Normalizes a local IP with its scope.
    /// </summary>
    public static bool TryAddress(string? value, [NotNullWhen(true)] out IPAddress? address)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.StartsWith('[') && text.EndsWith(']'))
        {
            text = text[1..^1];
        }

        address = null;
        if (text.Contains('[') || text.Contains(']') || !IPAddress.TryParse(text, out var parsed))
        {
            return false;
        }

        address = MappedAddress(parsed);
        return true;
    }

    /// <summary>
    /// Converts an IPv4-mapped address to IPv4.
    /// </summary>
    public static IPAddress MappedAddress(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
