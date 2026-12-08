using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AmneziaGeo.Server.Core.Tls;

namespace AmneziaGeo.Server.Tests;

public sealed class CertificateMaterialTests
{
    [Fact]
    public void IssuesMatchingMaterialWithDnsAndIpIdentities()
    {
        var now = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        var material = CertificateMaterial.Issue("Test TLS", ["Test.Example.", "пример.example", "192.0.2.31", "[2001:db8::31]"], 90, now);
        using var certificate = material.Load(now);

        Assert.True(certificate.HasPrivateKey);
        Assert.Equal(now.AddDays(90).UtcDateTime, certificate.NotAfter.ToUniversalTime());
        Assert.True(CertificateMaterial.Covers(certificate, "test.example"));
        Assert.True(CertificateMaterial.Covers(certificate, "пример.example"));
        Assert.True(CertificateMaterial.Covers(certificate, "192.0.2.31"));
        Assert.True(CertificateMaterial.Covers(certificate, "2001:db8::31"));
        Assert.False(CertificateMaterial.Covers(certificate, "other.example"));
    }

    [Fact]
    public void RejectsExpiredMaterialAndMismatchedKeys()
    {
        var now = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        var first = CertificateMaterial.Issue("First", ["first.example"], 1, now);
        var second = CertificateMaterial.Issue("Second", ["second.example"], 1, now);

        Assert.Throws<CryptographicException>(() => first.Load(now.AddDays(1)));
        Assert.Throws<CryptographicException>(() => new CertificateMaterial(first.Chain, second.PrivateKey).Load(now));
    }

    [Fact]
    public void SelfSignedCertificateRequiresExplicitTrust()
    {
        var now = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        var material = CertificateMaterial.Issue("Test TLS", ["test.example"], 90, now);
        using var certificate = material.Load(now);
        using var chain = new X509Chain();
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.VerificationTime = now.UtcDateTime;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;

        Assert.False(chain.Build(certificate));
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(certificate);
        Assert.True(chain.Build(certificate));
    }

    [Theory]
    [InlineData("127.0.0.1", "tls.example", 2)]
    [InlineData("127.0.0.1", "unknown.example", 1)]
    [InlineData("127.0.0.1", "127.0.0.1", 1)]
    [InlineData("::1", "tls.example", 2)]
    public async Task PresentsTheSelectedCertificateOverTls(string address, string targetHost, int expected)
    {
        var now = DateTimeOffset.UtcNow;
        using var fallback = CertificateMaterial.Issue("Default", [address], 1, now).Load(now);
        using var named = CertificateMaterial.Issue("Named", ["tls.example"], 1, now).Load(now);
        var ip = IPAddress.Parse(address);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(ip, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var bindings = new CertificateBindings([
            new(1, TlsTransport.Tcp, address, port, ""),
            new(2, TlsTransport.Tcp, address, port, "tls.example"),
        ]);

        using var client = new TcpClient(ip.AddressFamily);
        await client.ConnectAsync(ip, port, deadline.Token).ConfigureAwait(false);
        using var server = await listener.AcceptTcpClientAsync(deadline.Token).ConfigureAwait(false);
        using var serverTls = new SslStream(server.GetStream());
        using var clientTls = new SslStream(client.GetStream());
        var local = (IPEndPoint)server.Client.LocalEndPoint!;
        var chosen = 0L;
        var serverHandshake = serverTls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificateSelectionCallback = (_, host) =>
            {
                chosen = bindings.Pick(TlsTransport.Tcp, local.Address, local.Port, host)!.CertificateId;
                return chosen == 2 ? named : fallback;
            },
        }, deadline.Token);
        var expectedCertificate = expected == 2 ? named : fallback;
        var clientHandshake = clientTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = targetHost,
            RemoteCertificateValidationCallback = (_, candidate, _, _) =>
                candidate is not null && candidate.GetCertHashString(HashAlgorithmName.SHA256)
                == expectedCertificate.GetCertHashString(HashAlgorithmName.SHA256),
        }, deadline.Token);

        await Task.WhenAll(serverHandshake, clientHandshake).ConfigureAwait(false);
        Assert.Equal(expected, chosen);
    }
}
