using System.Net;
using AmneziaGeo.Server.Core.Tls;

namespace AmneziaGeo.Server.Tests;

public sealed class CertificateBindingsTests
{
    [Theory]
    [InlineData(" ", "*")]
    [InlineData("0.0.0.0", "*")]
    [InlineData("[::]", "*")]
    [InlineData("[::ffff:192.0.2.1]", "192.0.2.1")]
    [InlineData("[2001:DB8::0001]", "2001:db8::1")]
    [InlineData("fe80::1%12", "fe80::1%12")]
    public void NormalizesListenerAddresses(string entered, string expected)
    {
        var binding = CertificateBindings.Normalize(new CertificateBinding(1L, TlsTransport.Tcp, entered, 443, " BÜCHER.Example. "));

        Assert.Equal(expected, binding.Address);
        Assert.Equal("xn--bcher-kva.example", binding.ServerName);
    }

    [Fact]
    public void SelectsTheExactAddressBeforeAnyAddressForTheSameName()
    {
        var bindings = new CertificateBindings([
            new(1L, TlsTransport.Tcp, "*", 443, "vpn.example.org"),
            new(2L, TlsTransport.Tcp, "192.0.2.1", 443, "vpn.example.org"),
        ]);

        Assert.Equal(2L, bindings.Pick(TlsTransport.Tcp, IPAddress.Parse("::ffff:192.0.2.1"), 443, "VPN.example.org.")?.CertificateId);
        Assert.Equal(1L, bindings.Pick(TlsTransport.Tcp, IPAddress.Parse("192.0.2.2"), 443, "vpn.example.org")?.CertificateId);
        Assert.Null(bindings.Pick(TlsTransport.Tcp, IPAddress.Parse("192.0.2.1"), 443, "other.example.org"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("other.example.org")]
    [InlineData("192.0.2.1")]
    [InlineData("https://vpn.example.org")]
    public void SelectsTheExactAddressDefaultForAnUnknownName(string? serverName)
    {
        var bindings = new CertificateBindings([
            new(1L, TlsTransport.Tcp, "*", 443, ""),
            new(2L, TlsTransport.Tcp, "192.0.2.1", 443, ""),
            new(3L, TlsTransport.Tcp, "*", 443, "vpn.example.org"),
        ]);

        Assert.Equal(2L, bindings.Pick(TlsTransport.Tcp, IPAddress.Parse("192.0.2.1"), 443, serverName)?.CertificateId);
        Assert.Equal(1L, bindings.Pick(TlsTransport.Tcp, IPAddress.Parse("2001:db8::1"), 443, serverName)?.CertificateId);
    }

    [Fact]
    public void SelectsTheNameBeforeAnAddressDefaultAndKeepsTransportsAndPortsSeparate()
    {
        var bindings = new CertificateBindings([
            new(1L, TlsTransport.Tcp, "192.0.2.1", 443, ""),
            new(2L, TlsTransport.Tcp, "*", 443, "vpn.example.org"),
            new(3L, TlsTransport.Udp, "*", 443, "vpn.example.org"),
            new(4L, TlsTransport.Tcp, "*", 8443, "vpn.example.org"),
        ]);
        var local = IPAddress.Parse("192.0.2.1");

        Assert.Equal(2L, bindings.Pick(TlsTransport.Tcp, local, 443, "vpn.example.org")?.CertificateId);
        Assert.Equal(3L, bindings.Pick(TlsTransport.Udp, local, 443, "vpn.example.org")?.CertificateId);
        Assert.Equal(4L, bindings.Pick(TlsTransport.Tcp, local, 8443, "vpn.example.org")?.CertificateId);
        Assert.Null(bindings.Pick(TlsTransport.Udp, local, 8443, "vpn.example.org"));
    }

    [Theory]
    [InlineData("192.0.2.1", "::ffff:192.0.2.1")]
    [InlineData("0.0.0.0", "[::]")]
    public void RejectsTwoCertificatesForTheSameNormalizedListenerAndName(string first, string second)
    {
        Assert.Throws<ArgumentException>(() => new CertificateBindings([
            new(1L, TlsTransport.Tcp, first, 443, "BÜCHER.example."),
            new(2L, TlsTransport.Tcp, second, 443, "xn--bcher-kva.example"),
        ]));
    }

    [Fact]
    public void AllowsTheSameCertificateToBeAssignedTwice()
    {
        var bindings = new CertificateBindings([
            new(1L, TlsTransport.Tcp, "*", 443, "vpn.example.org"),
            new(1L, TlsTransport.Tcp, "*", 443, "VPN.example.org"),
        ]);

        Assert.Equal(1L, bindings.Pick(TlsTransport.Tcp, null, 443, "vpn.example.org")?.CertificateId);
    }

    [Theory]
    [InlineData("eth0", "vpn.example.org")]
    [InlineData("192.0.2.1:443", "vpn.example.org")]
    [InlineData("[2001:db8::1]:443", "vpn.example.org")]
    [InlineData("*", "*.example.org")]
    [InlineData("*", "192.0.2.1")]
    [InlineData("*", "[2001:db8::1]")]
    [InlineData("*", "vpn.example.org:443")]
    [InlineData("*", "vpn..example.org")]
    public void RejectsInvalidAddressesAndServerNames(string address, string name)
    {
        Assert.Throws<ArgumentException>(() => CertificateBindings.Normalize(new CertificateBinding(1L, TlsTransport.Tcp, address, 443, name)));
    }

    [Theory]
    [InlineData(0L, TlsTransport.Tcp, 443)]
    [InlineData(1L, (TlsTransport)42, 443)]
    [InlineData(1L, TlsTransport.Tcp, 0)]
    [InlineData(1L, TlsTransport.Tcp, 65536)]
    public void RejectsInvalidCertificatesTransportsAndPorts(long id, TlsTransport transport, int port)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CertificateBindings.Normalize(new CertificateBinding(id, transport, "*", port, "")));
    }
}
