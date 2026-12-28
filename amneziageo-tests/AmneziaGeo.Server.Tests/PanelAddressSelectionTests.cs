using System.Net;
using AmneziaGeo.Server.Api.Status;

namespace AmneziaGeo.Server.Tests;

public class PanelAddressSelectionTests
{
    [Fact]
    public void PrefersPublicDomainAddressesAndNormalizesDuplicates()
    {
        var addresses = PanelAddressSelection.Select(
            Ip("2606:4700:0000:0000::1111", "fd00::1", "::ffff:8.8.8.8", "1.1.1.1", "8.8.8.8",
                "2606:4700::1111"),
            Ip("9.9.9.9", "2a00:1450::1", "192.168.1.2"));

        Assert.Equal(["1.1.1.1", "8.8.8.8", "2606:4700::1111"], addresses);
    }

    [Fact]
    public void UsesPublicBoundAddressesWhenDomainHasOnlyLocalAddresses()
    {
        var addresses = PanelAddressSelection.Select(
            Ip("10.0.0.1", "fd00::1"),
            Ip("2a00:1450::1", "9.9.9.9", "172.16.0.2"));

        Assert.Equal(["9.9.9.9", "2a00:1450::1"], addresses);
    }

    [Fact]
    public void PrefersLocalDomainAddressesWhenThePanelConnectionUsesOne()
    {
        var addresses = PanelAddressSelection.Select(
            Ip("10.0.0.1", "fd00::1"),
            Ip("2a00:1450::1", "9.9.9.9", "10.0.0.1"),
            IPAddress.Parse("10.0.0.1"));

        Assert.Equal(["10.0.0.1", "fd00::1"], addresses);
    }

    [Fact]
    public void DoesNotIncludeLocalAddressesAlongsidePublicAddresses()
    {
        var addresses = PanelAddressSelection.Select(
            Ip("8.8.8.8", "fd00::1"),
            Ip("10.0.0.2", "fd00::2"));

        Assert.Equal(["8.8.8.8"], addresses);
    }

    [Fact]
    public void FallsBackToLocalAddressesFromBothSources()
    {
        var addresses = PanelAddressSelection.Select(
            Ip("100.64.0.1", "192.168.1.2", "fd00::1"),
            Ip("fd00::1", "fd00::2", "10.0.0.2", "172.16.0.2", "::ffff:192.168.1.2"));

        Assert.Equal(["10.0.0.2", "100.64.0.1", "172.16.0.2", "192.168.1.2", "fd00::1", "fd00::2"], addresses);
    }

    [Fact]
    public void ExcludesUnusableAndSpecialAddresses()
    {
        var addresses = PanelAddressSelection.Select(
            Ip("0.0.0.0", "127.1.2.3", "::ffff:127.0.0.1", "169.254.1.1", "192.0.0.1", "192.0.2.2",
                "192.88.99.1", "198.18.0.1", "198.51.100.2", "203.0.113.2", "224.1.1.1", "240.0.0.1",
                "255.255.255.255"),
            Ip("::", "::1", "fe80::1%5", "ff02::1", "100::1", "2001:2::1", "2001:db8::1", "2002::1",
                "3fff:123::1"));

        Assert.Empty(addresses);
    }

    [Fact]
    public void RemovesIpv6ZoneFromDashboardAddresses()
    {
        var addresses = PanelAddressSelection.Select(Ip("fd00::1%5"), Ip("fd00::1"));

        Assert.Equal(["fd00::1"], addresses);
    }

    private static IPAddress[] Ip(params string[] values) => [.. values.Select(IPAddress.Parse)];
}
