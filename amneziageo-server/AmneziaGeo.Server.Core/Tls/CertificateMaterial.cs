using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AmneziaGeo.Server.Core.Tls;

/// <summary>
/// Holds and validates TLS certificate material.
/// </summary>
public sealed class CertificateMaterial
{
    private readonly string _chain;
    private readonly string _privateKey;

    /// <summary>
    /// ctor
    /// </summary>
    public CertificateMaterial(string chain, string privateKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chain);
        ArgumentException.ThrowIfNullOrWhiteSpace(privateKey);
        _chain = chain;
        _privateKey = privateKey;
    }

    /// <summary>
    /// Returns the certificate chain.
    /// </summary>
    public string Chain => _chain;

    /// <summary>
    /// Returns the private key for storage.
    /// </summary>
    public string PrivateKey => _privateKey;

    /// <summary>
    /// Issues a self-signed TLS certificate for the supplied identities.
    /// </summary>
    public static CertificateMaterial Issue(string name, IEnumerable<string> identities, int days, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(days);

        var names = identities.Select(CertificateIdentity.Normalize).Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length == 0)
        {
            throw new ArgumentException("At least one DNS name or IP address is required.", nameof(identities));
        }

        var alternativeNames = new SubjectAlternativeNameBuilder();
        foreach (var identity in names)
        {
            if (IPAddress.TryParse(identity, out var address))
            {
                alternativeNames.AddIpAddress(address);
            }
            else
            {
                alternativeNames.AddDnsName(identity);
            }
        }

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var subject = new X500DistinguishedNameBuilder();
        subject.AddCommonName(name.Trim());
        var request = new CertificateRequest(subject.Build(), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(alternativeNames.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));

        using var certificate = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(days));
        return new CertificateMaterial(certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }

    /// <summary>
    /// Loads a certificate valid at the supplied time.
    /// </summary>
    public X509Certificate2 Load(DateTimeOffset now)
    {
        var certificate = ReadCertificate();
        try
        {
            if (certificate.NotBefore.ToUniversalTime() > now.UtcDateTime || now.UtcDateTime >= certificate.NotAfter.ToUniversalTime())
            {
                throw new CryptographicException("The TLS certificate is outside its validity period.");
            }

            var usages = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
            if (usages is not null && !usages.EnhancedKeyUsages.Cast<Oid>().Any(usage =>
                    usage.Value is "1.3.6.1.5.5.7.3.1" or "2.5.29.37.0"))
            {
                throw new CryptographicException("The TLS certificate does not allow server authentication.");
            }

            return certificate;
        }
        catch
        {
            certificate.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Checks the certificate SAN for the supplied identity.
    /// </summary>
    public static bool Covers(X509Certificate2 certificate, string identity)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return certificate.MatchesHostname(CertificateIdentity.Normalize(identity), allowWildcards: true, allowCommonName: false);
    }

    private X509Certificate2 ReadCertificate()
    {
        try
        {
            return X509Certificate2.CreateFromPem(_chain, _privateKey);
        }
        catch (ArgumentException ex)
        {
            throw new CryptographicException("The private key does not match the TLS certificate.", ex);
        }
    }

}
