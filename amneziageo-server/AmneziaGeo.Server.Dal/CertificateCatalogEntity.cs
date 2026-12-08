using AmneziaGeo.Server.Core.Tls;

namespace AmneziaGeo.Server.Dal;

internal sealed class CertificateCatalogEntity
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ChainPath { get; set; } = string.Empty;
    public string KeyPath { get; set; } = string.Empty;
}

internal sealed class CertificateBindingEntity
{
    public TlsTransport Transport { get; set; }
    public string Address { get; set; } = string.Empty;
    public int Port { get; set; }
    public string ServerName { get; set; } = string.Empty;
    public long CertificateId { get; set; }
}
