namespace AmneziaGeo.Server.Core.Tls;

/// <summary>
/// Transport of a TLS listener.
/// </summary>
public enum TlsTransport
{
    Tcp,
    Udp,
}

/// <summary>
/// Assigns a certificate to a listener and server name.
/// </summary>
/// <param name="CertificateId">The catalog certificate.</param>
/// <param name="Transport">The listener transport.</param>
/// <param name="Address">The local IP address or an asterisk for any address.</param>
/// <param name="Port">The local port.</param>
/// <param name="ServerName">The SNI host or an empty name for the listener default.</param>
public sealed record CertificateBinding(long CertificateId, TlsTransport Transport, string Address, int Port, string ServerName);
