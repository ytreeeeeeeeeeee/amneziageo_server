using System.Net;
using System.Net.Http.Json;
using AmneziaGeo.Server.Api.Firewall;
using AmneziaGeo.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Firewall;
using AmneziaGeo.Server.Routing.Host;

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

    [Fact]
    public async Task OnlyTheReportedProtocolCanBeAllowed()
    {
        var tools = new Tools();
        tools.Answers["iptables-save"] = new CommandResult(0, Filter, "");
        tools.Answers["ip -4"] = new CommandResult(0, """[{"dev":"eth0"}]""", "");
        tools.Answers["ufw status"] = new CommandResult(0, "Status: active", "");
        var host = new FirewallHost(tools, new Ledger(), "ufw");
        var diagnostics = new TunnelFirewall(tools, Microsoft.Extensions.Logging.Abstractions.NullLogger<TunnelFirewall>.Instance);
        var config = new ServerConfig { Id = 22, Name = "awg1", Address = ["10.77.66.1/24"], IsEnabled = true };
        var resolver = new DnsState();
        resolver.Took(new DnsSettings { IsEnabled = true, Port = 53 });
        resolver.Started(["10.77.66.1"], DateTimeOffset.UtcNow);
        var tcp = new TunnelFirewallCheck("dns", "awg1", "10.77.66.0/24", "10.77.66.1", 53, "tcp", TunnelFirewall.MissingUserAllow);
        var forward = new TunnelFirewallCheck("forward", "awg1", "10.77.66.0/24", "eth0", 0, "", TunnelFirewall.MissingUserAllow);

        Task<FirewallSync> Allow(params TunnelFirewallCheck[] checks) =>
            diagnostics.AllowAsync(config, resolver, null, host, checks, CancellationToken.None);

        Assert.False((await Allow(tcp with { Port = 22 }).ConfigureAwait(false)).IsDone);
        Assert.False((await Allow(tcp with { Protocol = "udp" }).ConfigureAwait(false)).IsDone);
        Assert.False((await Allow(tcp with { Interface = "awg0" }).ConfigureAwait(false)).IsDone);
        Assert.False((await Allow(tcp with { State = PortState.Closed }).ConfigureAwait(false)).IsDone);
        Assert.False((await Allow(tcp, forward).ConfigureAwait(false)).IsDone);
        Assert.False(tools.Called("ufw "));
        Assert.False((await Allow(tcp).ConfigureAwait(false)).IsDone);
        Assert.True(tools.Called("ufw allow in on awg1 from 10.77.66.0/24 to 10.77.66.1 port 53 proto tcp comment amneziageo vpn 22"));
        Assert.False(tools.Called("ufw route"));
        Assert.Contains("iptables-save -t filter", tools.Calls.SkipWhile(line => !line.StartsWith("ufw allow", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("ufw route deny in on awg1 out on eth0 from 10.77.66.0/24", "ufw route allow")]
    [InlineData("ufw route deny in on awg1", "ufw route prepend allow")]
    public async Task ConfirmedBlockIsLimitedToTheSelectedSubnet(string existing, string action)
    {
        var tools = new Tools();
        tools.Answers["ufw status"] = new CommandResult(0, "Status: active", "");
        tools.Answers["ufw show added"] = new CommandResult(0, existing, "");
        var host = new FirewallHost(tools, new Ledger(), "ufw");
        var path = new TunnelFirewallCheck("forward", "awg1", "10.77.66.0/24", "eth0", 0, "", PortState.Closed);
        var sync = await host.AllowTunnelAsync(22, [path], CancellationToken.None).ConfigureAwait(false);
        Assert.True(sync.IsDone);
        Assert.Equal(action + " in on awg1 out on eth0 from 10.77.66.0/24 comment amneziageo vpn 22", tools.Calls.Last());
    }

    [Fact]
    public async Task TargetedRulesFollowTheInterfaceWithoutOpeningPublicPorts()
    {
        var tools = new Tools();
        tools.Answers["ufw show added"] = new CommandResult(0, """
            ufw allow in on awg1 from 10.77.66.0/24 to 10.77.66.1 port 53 proto tcp comment 'amneziageo vpn 22'
            ufw route allow in on awg1 out on eth0 from 10.77.66.0/24 comment 'amneziageo vpn 22'
            ufw allow 22/tcp comment 'ssh'
            """, "");
        var host = new FirewallHost(tools, new Ledger(), "ufw");
        var config = new ServerConfig { Id = 22, Name = "awg1", Address = ["10.77.66.1/24"], IsEnabled = true, Opened = false };
        var plan = FirewallPlan.Of([config], new AmneziaGeo.Server.Core.Panel.PanelSettings(),
            new AmneziaGeo.Server.Core.Panel.SubscriptionSettings(), new DnsSettings { IsEnabled = true, Port = 53 });
        await host.ApplyAsync(plan, CancellationToken.None).ConfigureAwait(false);
        Assert.Single(tools.Calls);
        await host.ApplyAsync(FirewallPlan.None, CancellationToken.None).ConfigureAwait(false);
        Assert.True(tools.Called("ufw delete allow in on awg1"));
        Assert.True(tools.Called("ufw route delete allow in on awg1"));
        Assert.False(tools.Called("ufw delete allow 22"));
    }

    [Fact]
    public async Task ApiScopesTheRepairToTheReportedPathAndRechecks()
    {
        using var bench = new Bench();
        var config = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1") with
        {
            Address = ["10.77.66.1/24"], IsEnabled = true, Opened = false,
        }, CancellationToken.None).ConfigureAwait(false)).Record!;
        var tools = new FirewallCommands();
        await using var app = await PlainWireGuardApiTests.CreateAsync(bench, configure: server =>
        {
            server.Use(async (context, next) =>
            {
                if (context.Request.Headers.ContainsKey("Read-Only"))
                {
                    context.Items["amneziageo.caller"] = new Principal(1, "viewer", AuthScheme.Password, 1,
                        new HashSet<string> { Scopes.ReadState });
                }
                await next(context).ConfigureAwait(false);
            });
            server.MapFirewall();
        }, services: services =>
        {
            services.AddSingleton<IHostCommands>(tools);
            services.AddSingleton(new FirewallHost(tools, new Ledger(), "ufw"));
        }).ConfigureAwait(false);
        using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var path = $"/api/firewall/tunnel/{config.Id}";
        var before = await api.GetFromJsonAsync<TunnelFirewallStatus>(path).ConfigureAwait(false);
        var selected = before!.Checks.Where(check => check.Kind == "forward").ToArray();
        Assert.Equal(TunnelFirewall.MissingUserAllow, Assert.Single(selected).State);
        api.DefaultRequestHeaders.Add("Read-Only", "yes");
        using var denied = await api.PostAsJsonAsync(path + "/allow", selected).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(0, tools.Added);
        api.DefaultRequestHeaders.Remove("Read-Only");
        using var allowed = await api.PostAsJsonAsync(path + "/allow", selected).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
        using var stale = await api.PostAsJsonAsync(path + "/allow", selected).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(1, tools.Added);
        Assert.False((await bench.Configs.FindAsync(config.Id, CancellationToken.None).ConfigureAwait(false))!.Opened);
    }

    private sealed class FirewallCommands : IHostCommands
    {
        public int Added { get; private set; }

        public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> arguments, string? input, CancellationToken ct)
        {
            if (file == "ufw" && arguments is ["route", "allow", "in", "on", "awg1", "out", "on", "eth0", "from", "10.77.66.0/24", "comment", _])
            {
                Added++;
            }

            var output = file switch
            {
                "iptables-save" => Filter + (Added == 0 ? "" : "\n-A ufw-user-forward -s 10.77.66.0/24 -i awg1 -o eth0 -j ACCEPT"),
                "ip" => """[{"dev":"eth0"}]""",
                "ufw" when arguments is ["status"] => "Status: active",
                _ => "",
            };
            return Task.FromResult(new CommandResult(0, output, ""));
        }
    }

    private static TunnelTraffic Dns(string target, string protocol) =>
        new("awg1", AwgAllowedIp.Parse("10.77.66.0/24"), "", IPAddress.Parse(target), 53, protocol);

    private static TunnelTraffic Forward(string inbound, string source, string outbound) =>
        new(inbound, AwgAllowedIp.Parse(source), outbound);
}
