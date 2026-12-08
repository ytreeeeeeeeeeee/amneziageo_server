using System.Net;

namespace AmneziaGeo.Server.Core.Tls;

/// <summary>
/// Selects certificates from explicit listener assignments.
/// </summary>
public sealed class CertificateBindings
{
    private const string AnyAddress = "*";
    private readonly Dictionary<(TlsTransport Transport, string Address, int Port, string ServerName), CertificateBinding> _bindings = [];

    /// <summary>
    /// ctor
    /// </summary>
    public CertificateBindings(IEnumerable<CertificateBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);

        foreach (var item in bindings)
        {
            var binding = Normalize(item);
            var key = (binding.Transport, binding.Address, binding.Port, binding.ServerName);
            if (!_bindings.TryAdd(key, binding) && _bindings[key].CertificateId != binding.CertificateId)
            {
                throw new ArgumentException(
                    $"Two certificates are assigned to the same TLS listener and name ({binding.Transport}, {binding.Address}, {binding.Port}, {binding.ServerName}).",
                    nameof(bindings));
            }
        }
    }

    /// <summary>
    /// Selects the assignment for the server name or the listener default.
    /// </summary>
    public CertificateBinding? Pick(TlsTransport transport, IPAddress? localAddress, int port, string? serverName)
    {
        return PickNamed(transport, localAddress, port, serverName) ?? PickDefault(transport, localAddress, port);
    }

    /// <summary>
    /// Selects the assignment for an exact server name.
    /// </summary>
    public CertificateBinding? PickNamed(TlsTransport transport, IPAddress? localAddress, int port, string? serverName) =>
        TryServerName(serverName, out var host) && host.Length > 0
            ? Find(transport, localAddress is null ? AnyAddress : FormatAddress(localAddress), port, host) : null;

    /// <summary>
    /// Selects the listener default.
    /// </summary>
    public CertificateBinding? PickDefault(TlsTransport transport, IPAddress? localAddress, int port) =>
        Find(transport, localAddress is null ? AnyAddress : FormatAddress(localAddress), port, string.Empty);

    /// <summary>
    /// Reports whether a listener has any assignments.
    /// </summary>
    public bool Has(TlsTransport transport, IPAddress? localAddress, int port)
    {
        var address = localAddress is null ? AnyAddress : FormatAddress(localAddress);
        return _bindings.Keys.Any(key => key.Transport == transport && key.Port == port
            && (address == AnyAddress || key.Address == AnyAddress || key.Address == address));
    }

    /// <summary>
    /// Normalizes and validates a certificate assignment.
    /// </summary>
    public static CertificateBinding Normalize(CertificateBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);

        if (binding.CertificateId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(binding), binding.CertificateId, "The certificate identifier must be positive.");
        }

        if (binding.Transport is not (TlsTransport.Tcp or TlsTransport.Udp))
        {
            throw new ArgumentOutOfRangeException(nameof(binding), binding.Transport, "The TLS listener transport must be TCP or UDP.");
        }

        if (binding.Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(binding), binding.Port, "The TLS listener port must be between 1 and 65535.");
        }

        if (!TryServerName(binding.ServerName, out var host))
        {
            throw new ArgumentException("The TLS server name must be a DNS name or empty for the listener default.", nameof(binding));
        }

        return binding with { Address = NormalizeAddress(binding.Address), ServerName = host };
    }

    private CertificateBinding? Find(TlsTransport transport, string address, int port, string serverName) =>
        _bindings.GetValueOrDefault((transport, address, port, serverName))
        ?? _bindings.GetValueOrDefault((transport, AnyAddress, port, serverName));

    private static bool TryServerName(string? value, out string name)
    {
        name = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        return CertificateIdentity.TryDnsName(value, out name);
    }

    private static string NormalizeAddress(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0 || text == AnyAddress)
        {
            return AnyAddress;
        }

        return CertificateIdentity.TryAddress(text, out var address)
            ? FormatAddress(address)
            : throw new ArgumentException("The TLS listener address must be an IP address or an asterisk.", nameof(value));
    }

    private static string FormatAddress(IPAddress address)
    {
        var normalized = CertificateIdentity.MappedAddress(address);

        return normalized.Equals(IPAddress.Any) || normalized.Equals(IPAddress.IPv6Any) ? AnyAddress : normalized.ToString();
    }
}
