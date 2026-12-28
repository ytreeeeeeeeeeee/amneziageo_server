using System.Net;
using System.Net.Sockets;
using AmneziaGeo.Server.Api.Clients;
using AmneziaGeo.Server.Api.Dns;
using AmneziaGeo.Server.Api.Rules;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Route;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Outbound;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

#pragma warning disable xUnit1030

namespace AmneziaGeo.Server.Tests;

public class TemplateRenewTests
{
    [Fact]
    public async Task RangesADayOldAreWorkedOutAnew()
    {
        using var bench = new Bench();
        using var server = new NameServer(("example.com", "93.184.216.34"));
        var template = await StaleAsync(bench, TimeSpan.FromDays(2), "10.0.0.0/8", "domain:example.com");

        var renewed = await Renewer(bench, server.Point).RenewAsync(TemplateSchedule.Age, CancellationToken.None);
        var read = await bench.Templates.FindAsync(template.Id, CancellationToken.None);

        Assert.Equal(["blocked"], renewed);
        Assert.Equal(["10.0.0.0/8", "93.184.216.34/32"], read!.AllowedIps);
        Assert.Empty(read.Missed);
        Assert.Equal(bench.Clock.Now, read.RefreshedUtc);
        Assert.Equal(template.UpdatedUtc, read.UpdatedUtc);
    }

    [Fact]
    public async Task RangesYoungerThanADayWaitUnlessEveryTemplateIsAskedFor()
    {
        using var bench = new Bench();
        using var server = new NameServer(("example.com", "93.184.216.34"));
        await StaleAsync(bench, TimeSpan.FromHours(23), "domain:example.com");
        var renewer = Renewer(bench, server.Point);

        var aged = await renewer.RenewAsync(TemplateSchedule.Age, CancellationToken.None);
        var all = await renewer.RenewAsync(null, CancellationToken.None);

        Assert.Empty(aged);
        Assert.Equal(["blocked"], all);
    }

    [Fact]
    public async Task SilentNameServersLeaveTheRangesAsTheyWere()
    {
        using var bench = new Bench();
        var template = await StaleAsync(bench, TimeSpan.FromDays(2), "10.0.0.0/8", "domain:example.com");

        var renewed = await Renewer(bench, Closed()).RenewAsync(null, CancellationToken.None);
        var read = await bench.Templates.FindAsync(template.Id, CancellationToken.None);

        Assert.Empty(renewed);
        Assert.Equal(template.AllowedIps, read!.AllowedIps);
        Assert.Equal(template.RefreshedUtc, read.RefreshedUtc);
    }

    [Fact]
    public async Task APassTheNameServersKeptSilentOnTellsWhy()
    {
        using var bench = new Bench();
        var template = await StaleAsync(bench, TimeSpan.FromDays(2), "domain:example.com");

        var pass = await Refresher(bench, Closed()).RenewAsync(template, CancellationToken.None);

        Assert.NotNull(pass.Silence);
        Assert.Same(template, pass.Template);
    }

    [Fact]
    public async Task RenewalDoesNotSendIpv4DnsThroughAnIpv6OnlyOutbound()
    {
        using var bench = new Bench();
        using var server = new NameServer(("example.com", "93.184.216.34"));
        var outbound = await bench.Outbounds.AddAsync(new InterfaceOutboundConfig
        {
            Name = "ipv6-exit", Device = "test6", Ipv6 = true,
        }, CancellationToken.None);
        Assert.True(outbound.IsOk, outbound.Message);
        var template = await StaleAsync(bench, TimeSpan.FromDays(2), "domain:example.com");

        var pass = await Refresher(bench, server.Point, outbound.Record!).RenewAsync(template, CancellationToken.None);

        Assert.Same(template, pass.Template);
        Assert.Equal("the outbound 'ipv6-exit' does not support the name server's IP family", pass.Silence);
    }

    [Fact]
    public async Task NetworksAreWorkedOutWithoutTheNameServers()
    {
        using var bench = new Bench();
        var template = await StaleAsync(bench, TimeSpan.FromDays(2), "10.0.0.0/8");

        var pass = await Refresher(bench, Closed()).RenewAsync(template, CancellationToken.None);

        Assert.Null(pass.Silence);
        Assert.Equal(["10.0.0.0/8"], pass.Template.AllowedIps);
        Assert.Equal(bench.Clock.Now, pass.Template.RefreshedUtc);
    }

    [Fact]
    public async Task ATimeoutAfterOtherAnswersKeepsOnlyTheMissingNamesLastAddresses()
    {
        using var bench = new Bench();
        using var first = new NameServer(("a.example", "192.0.2.10"), ("b.example", "192.0.2.11"));
        var held = await StaleAsync(bench, TimeSpan.FromDays(2), "10.0.0.0/8", "a.example", "b.example").ConfigureAwait(false);
        var ct = CancellationToken.None;
        await Renewer(bench, first.Point).RenewAsync(null, ct).ConfigureAwait(false);
        var initial = await bench.Templates.FindAsync(held.Id, ct).ConfigureAwait(false);
        Assert.Equal(["10.0.0.0/8", "192.0.2.10/31"], initial!.AllowedIps);

        bench.Clock.Pass(TimeSpan.FromDays(2));
        using var partial = new NameServer(("a.example", "192.0.2.20")) { Drop = "b.example" };
        var changed = await Renewer(bench, partial.Point).RenewAsync(TemplateSchedule.Age, ct).ConfigureAwait(false);
        var updated = await bench.Templates.FindAsync(held.Id, ct).ConfigureAwait(false);
        Assert.Equal(["10.0.0.0/8", "192.0.2.11/32", "192.0.2.20/32"], updated!.AllowedIps);
        Assert.Equal(["blocked"], changed);
        Assert.Equal(bench.Clock.Now, updated.RefreshedUtc);

        bench.Clock.Pass(TimeSpan.FromHours(1));
        using var recovered = new NameServer(("a.example", "192.0.2.20"), ("b.example", "192.0.2.30"));
        var retry = Renewer(bench, recovered.Point);
        Assert.Equal(["blocked"], await retry.RenewAsync(TemplateSchedule.Age, ct).ConfigureAwait(false));
        var final = await bench.Templates.FindAsync(held.Id, ct).ConfigureAwait(false);
        Assert.Equal(["10.0.0.0/8", "192.0.2.20/32", "192.0.2.30/32"], final!.AllowedIps);
        Assert.Equal(bench.Clock.Now, final.RefreshedUtc);
        Assert.Empty(await retry.RenewAsync(TemplateSchedule.Age, ct).ConfigureAwait(false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LegacySnapshotSurvivesPartialThenFullFailureUntilRecovery(bool useDefault)
    {
        using var bench = new Bench();
        var ct = CancellationToken.None;
        var store = bench.Templates;
        var template = new ClientTemplate
        {
            Name = useDefault ? TemplateDefaults.Name : "legacy",
            Entries = ["a.example", "b.example", "10.0.0.0/8"],
            AllowedIps = ["10.0.0.0/8", "192.0.2.10/31"],
            RefreshedUtc = bench.Clock.Now - TimeSpan.FromDays(2),
        };
        var made = useDefault
            ? await store.ChangeDefaultAsync(template, null, ct).ConfigureAwait(false)
            : await store.AddAsync(template, ct).ConfigureAwait(false);
        var id = useDefault ? (long?)null : made.Record!.Id;
        var log = new RefreshLog();
        using var partial = new NameServer(("a.example", "192.0.2.20")) { Fail = name => name == "b.example" };
        var renewer = new TemplateRenewer(store, Refresher(bench, partial.Point), bench.Clock, log);
        Assert.Equal([template.Name], await renewer.RenewAsync(null, ct).ConfigureAwait(false));
        var refreshed = (await store.EffectiveAsync(id, ct).ConfigureAwait(false))!;
        Assert.Equal(["10.0.0.0/8", "192.0.2.10/31", "192.0.2.20/32"], refreshed.AllowedIps);
        Assert.Equal(template.AllowedIps, refreshed.DnsSnapshot!.LegacyRanges);
        Assert.Equal(bench.Clock.Now, refreshed.RefreshedUtc);
        Assert.Contains("partial refresh, 2 of 4 DNS queries failed", Assert.Single(log.Warnings));

        bench.Clock.Pass(TimeSpan.FromHours(1));
        using var failed = new NameServer { Fail = _ => true };
        var offline = new TemplateRenewer(store, Refresher(bench, failed.Point), bench.Clock, log);
        Assert.Empty(await offline.RenewAsync(TemplateSchedule.Age, ct).ConfigureAwait(false));
        Assert.Equivalent(refreshed, await store.EffectiveAsync(id, ct).ConfigureAwait(false));
        Assert.Contains("all 4 DNS queries failed", log.Warnings.Last());

        bench.Clock.Pass(TimeSpan.FromHours(1));
        using var ready = new NameServer(("a.example", "192.0.2.30"), ("b.example", "192.0.2.40"));
        Assert.Equal([template.Name], await Renewer(bench, ready.Point).RenewAsync(TemplateSchedule.Age, ct).ConfigureAwait(false));
        var final = (await store.EffectiveAsync(id, ct).ConfigureAwait(false))!;
        Assert.Equal(["10.0.0.0/8", "192.0.2.30/32", "192.0.2.40/32"], final.AllowedIps);
        Assert.Empty(final.DnsSnapshot!.LegacyRanges);
        Assert.False(final.DnsSnapshot.Retry);
        Assert.Equal(bench.Clock.Now, final.RefreshedUtc);
    }

    private sealed class RefreshLog : ILogger<TemplateRenewer>
    {
        public List<string> Warnings { get; } = [];

        public bool IsEnabled(LogLevel logLevel) => true;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
        {
            if (level == LogLevel.Warning)
            {
                Warnings.Add(format(state, ex));
            }
        }
    }

    // Adds a template whose ranges were worked out the given time ago and hold an address no entry gives now.
    private static async Task<ClientTemplate> StaleAsync(Bench bench, TimeSpan age, params string[] entries)
    {
        var added = await bench.Templates.AddAsync(
            new ClientTemplate
            {
                Name = "blocked",
                Entries = entries,
                AllowedIps = ["192.0.2.9/32"],
                RefreshedUtc = bench.Clock.Now - age,
            },
            CancellationToken.None);
        Assert.True(added.IsOk, added.Message);

        return added.Record!;
    }

    private static TemplateRenewer Renewer(Bench bench, IPEndPoint server) =>
        new(bench.Templates, Refresher(bench, server), bench.Clock, NullLogger<TemplateRenewer>.Instance);

    private static TemplateRefresher Refresher(Bench bench, IPEndPoint server, OutboundConfig? outbound = null)
    {
        var plans = new RoutePlans();
        var rule = new TrafficRule { Id = 1, Name = "template-dns", Dns = [$"{server.Address}:{server.Port}"] };
        var access = outbound is null ? RouteAction.Direct : RouteAction.Out;
        IReadOnlyList<OutboundConfig> exits = outbound is null ? [] : [outbound];
        plans.Keep(RoutePlan.Build(
            [new RouteRule { Id = 1, Name = "templates", Action = access, Outbound = outbound?.Name ?? "", RuleIds = [1], Criteria = [rule] }],
            exits, GeoIndex.Load([], bench.GeoFiles), []));
        var sets = new DnsSets(new Ledger());
        var routing = new RouteApplier(bench.Rules, bench.Outbounds, bench.Balancers, bench.Configs,
            bench.Geo, bench.Resolver, new DnsState(), bench.GeoFiles, plans, new BalanceLive(), sets, bench.Clients,
            null!, null!, null!, bench.Templates, new StandInBook(bench.Clock), new Ledger(), NullLogger<RouteApplier>.Instance);

        return new TemplateRefresher(bench.Geo, bench.GeoFiles, routing, bench.Clock);
    }

    // Returns a port of the loopback nobody listens on.
    private static IPEndPoint Closed()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));

        return (IPEndPoint)socket.Client.LocalEndPoint!;
    }

    // Answers the questions about the names it holds on a port of the loopback.
    private sealed class NameServer : IDisposable
    {
        private readonly UdpClient _socket = new(new IPEndPoint(IPAddress.Loopback, 0));

        private readonly CancellationTokenSource _stop = new();

        private readonly Dictionary<string, IPAddress> _book;

        public NameServer(params (string Name, string Address)[] book)
        {
            _book = book.ToDictionary(
                one => one.Name,
                one => IPAddress.Parse(one.Address),
                StringComparer.OrdinalIgnoreCase);
            _ = RunAsync();
        }

        public string? Drop { get; init; }

        public Func<string, bool>? Fail { get; init; }

        public IPEndPoint Point => (IPEndPoint)_socket.Client.LocalEndPoint!;

        public void Dispose()
        {
            _stop.Cancel();
            _socket.Dispose();
            _stop.Dispose();
        }

        private async Task RunAsync()
        {
            try
            {
                while (true)
                {
                    var got = await _socket.ReceiveAsync(_stop.Token);
                    var asked = DnsMessage.Read(got.Buffer)!;
                    if (asked.Question == Drop)
                    {
                        continue;
                    }

                    var family = asked.Type == DnsRecordType.A ? AddressFamily.InterNetwork : AddressFamily.InterNetworkV6;
                    var fitting = _book.TryGetValue(asked.Question, out var address) && address.AddressFamily == family
                        ? new[] { address }
                        : [];
                    var reply = Fail?.Invoke(asked.Question) == true
                        ? DnsMessage.Refusal(got.Buffer, DnsMessage.ServerFailure)
                        : Answer(got.Buffer, asked.Type, fitting);
                    await _socket.SendAsync(reply, got.RemoteEndPoint, _stop.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
            }
        }

        private static byte[] Answer(byte[] question, DnsRecordType type, IPAddress[] addresses)
        {
            var packet = new List<byte>(question);
            packet[2] = 0x81;
            packet[3] = 0x80;
            packet[6] = (byte)(addresses.Length >> 8);
            packet[7] = (byte)addresses.Length;
            foreach (var address in addresses)
            {
                var data = address.GetAddressBytes();
                packet.AddRange([0xC0, 0x0C, 0, (byte)type, 0, 1, 0, 0, 0x0E, 0x10, 0, (byte)data.Length]);
                packet.AddRange(data);
            }

            return [.. packet];
        }
    }
}
