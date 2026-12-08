using System.Net;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Firewall;

namespace AmneziaGeo.Server.Tests;

public sealed class TunnelFirewallTests
{
    private const string Filter = """
        *filter
        :INPUT DROP [0:0]
        :FORWARD DROP [0:0]
        -A INPUT -j ufw-before-input
        -A ufw-user-forward -s 10.8.0.0/24 -i awg0 -o eth0 -j ACCEPT
        -A ufw-user-input -s 10.77.66.0/24 -d 10.77.66.1/32 -i awg1 -p udp -m udp --dport 53 -j ACCEPT
        -A ufw-user-input -d 10.77.66.9/32 -i awg1 -p tcp -m tcp --dport 53 -j ACCEPT
        """;

    [Fact]
    public void PublicListenerRulesDoNotAllowDnsOrForwarding()
    {
        const string listener = "-A ufw-user-input -p udp -m udp --dport 51820 -j ACCEPT\n";
        var table = Filter + "\n" + listener;

        Assert.Equal(TunnelFirewall.MissingUserAllow, UfwTraffic.State(table, Dns("10.77.66.1", "tcp")));
        Assert.Equal(PortState.Open, UfwTraffic.State(table, Dns("10.77.66.1", "udp")));
        Assert.Equal(TunnelFirewall.MissingUserAllow, UfwTraffic.State(table, Forward("awg1", "10.77.66.0/24", "eth0")));
        Assert.Equal(PortState.Open, UfwTraffic.State(table, Forward("awg0", "10.8.0.0/24", "eth0")));
        Assert.Equal(TunnelFirewall.MissingUserAllow, UfwTraffic.State(table, Forward("awg0", "10.8.0.0/24", "eth1")));
    }

    [Fact]
    public void EarlierDenyAndPartialCoverageAreDistinguished()
    {
        var before = """
            :INPUT DROP [0:0]
            -A ufw-user-input -s 10.77.66.0/24 -i awg1 -p udp -m comment --comment "own rule" -j DROP
            """;
        Assert.Equal(PortState.Closed, UfwTraffic.State(before + "\n" + Filter, Dns("10.77.66.1", "udp")));

        var partial = Filter + "\n-A ufw-user-forward -s 10.77.66.0/25 -i awg1 -o eth0 -j ACCEPT";
        Assert.Equal(PortState.Unknown, UfwTraffic.State(partial, Forward("awg1", "10.77.66.0/24", "eth0")));
    }

    [Fact]
    public void DnsAndDirectForwardChecksUseTheRightFamilyAndListener()
    {
        var config = new ServerConfig { Name = "awg1", Address = ["10.77.66.1/24", "fd44:44::1/64"] };
        var resolver = new DnsState();
        resolver.Took(new DnsSettings { IsEnabled = true, Port = 53 });
        resolver.Started(["10.77.66.1", "fd44:44::1"], DateTimeOffset.UtcNow);
        var four = new TunnelFirewallFamily(Filter, "eth0");
        var ipv6 = """
            :INPUT DROP [0:0]
            :FORWARD DROP [0:0]
            -A INPUT -j ufw6-before-input
            -A ufw6-user-input -i awg1 -p udp -m udp --dport 53 -j ACCEPT
            """;
        Assert.True(UfwTraffic.Active(ipv6));
        var six = new TunnelFirewallFamily(ipv6, "eth1");
        var checks = TunnelFirewall.Check(config, resolver, four, six).ToArray();

        Assert.Equal(6, checks.Length);
        Assert.Contains(checks, one => one.Kind == "forward" && one.Source == "fd44:44::/64"
            && one.Destination == "eth1" && one.State == TunnelFirewall.MissingUserAllow);
        Assert.Contains(checks, one => one.Kind == "dns" && one.Destination == "fd44:44::1"
            && one.Protocol == "udp" && one.State == PortState.Open);
        Assert.Contains(checks, one => one.Kind == "dns" && one.Destination == "fd44:44::1"
            && one.Protocol == "tcp" && one.State == TunnelFirewall.MissingUserAllow);

        var withoutDirect = TunnelFirewall.Check(config, resolver, four, six, direct: false).ToArray();
        Assert.Equal(4, withoutDirect.Length);
        Assert.All(withoutDirect, one => Assert.Equal("dns", one.Kind));

        resolver.Stopped();
        Assert.All(TunnelFirewall.Check(config, resolver, four, six), one => Assert.Equal("forward", one.Kind));
    }

    [Theory]
    [InlineData("[{\"dst\":\"default\",\"dev\":\"eth0\"}]", "eth0")]
    [InlineData("[{\"dst\":\"default\",\"dev\":\"eth0\"},{\"dst\":\"default\",\"dev\":\"eth1\"}]", "")]
    [InlineData("[{\"dst\":\"default\",\"nexthops\":[{\"dev\":\"eth0\"}]}]", "")]
    [InlineData("[]", "")]
    public void TheDefaultInterfaceMustBeUnambiguous(string routes, string expected) =>
        Assert.Equal(expected, TunnelFirewallFamily.DirectDevice(routes));

    private static TunnelTraffic Dns(string target, string protocol) =>
        new("awg1", AwgAllowedIp.Parse("10.77.66.0/24"), "", IPAddress.Parse(target), 53, protocol);

    private static TunnelTraffic Forward(string inbound, string source, string outbound) =>
        new(inbound, AwgAllowedIp.Parse(source), outbound);
}
