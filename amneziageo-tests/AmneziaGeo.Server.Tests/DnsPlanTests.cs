using System.Net;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Outbound;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Tests;

public class DnsPlanTests
{
    private static readonly OutboundConfig[] Ways =
    [
        new LocalOutboundConfig { Name = "direct", Kind = OutboundKind.Local, Mark = 0xA601, Table = OutboundRules.MainTable },
    ];

    private static readonly DnsSettings On = DnsDefaults.Settings with { IsEnabled = true, Port = 5300 };

    [Fact]
    public void AnAnswerIsGivenBackUnderTheNumberOfTheAsking()
    {
        var clock = new Clock(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var cache = new DnsCache(16, clock);
        var answer = DnsBuilder.Answer(5, "a.test", DnsRecordType.A, new Told("a.test", DnsRecordType.A, 60, "1.2.3.4"));

        cache.Keep("a.test", DnsRecordType.A, answer, TimeSpan.FromMinutes(5));
        var held = cache.Take("a.test", DnsRecordType.A, 9);

        Assert.NotNull(held);
        Assert.Equal(9, DnsMessage.Read(held)!.Id);
    }

    [Fact]
    public void AnAnswerThatRanOutIsNotGivenBack()
    {
        var clock = new Clock(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var cache = new DnsCache(16, clock);
        cache.Keep("a.test", DnsRecordType.A, DnsBuilder.Question(1, "a.test"), TimeSpan.FromMinutes(1));

        clock.Pass(TimeSpan.FromMinutes(2));

        Assert.Null(cache.Take("a.test", DnsRecordType.A, 1));
    }

    [Fact]
    public void ACacheOfNoAnswersHoldsNothing()
    {
        var cache = new DnsCache(0);
        cache.Keep("a.test", DnsRecordType.A, DnsBuilder.Question(1, "a.test"), TimeSpan.FromMinutes(1));

        Assert.Equal(0, cache.Count);
        Assert.Null(cache.Take("a.test", DnsRecordType.A, 1));
    }

    [Fact]
    public void ACacheKeepsToItsSize()
    {
        var cache = new DnsCache(4);
        for (var i = 0; i < 12; i++)
        {
            cache.Keep($"name{i}.test", DnsRecordType.A, DnsBuilder.Question(1, "a.test"), TimeSpan.FromMinutes(5));
        }

        Assert.True(cache.Count <= 4, $"the cache holds {cache.Count} answers");
    }

    [Fact]
    public void ReplacingAnAnswerAtCapacityKeepsTheOtherLiveAnswer()
    {
        var clock = new Clock(DateTimeOffset.UnixEpoch);
        var cache = new DnsCache(2, clock);
        var shortTtl = TimeSpan.FromSeconds(5);
        var longTtl = TimeSpan.FromMinutes(5);
        var elapsed = TimeSpan.FromSeconds(10);
        var answer = DnsBuilder.Question(1, "same.test");
        cache.Keep("same.test", DnsRecordType.A, answer, shortTtl, "one");
        cache.Keep("same.test", DnsRecordType.A, answer, longTtl, "two");
        cache.Keep("same.test", DnsRecordType.A, answer, longTtl, "one");
        clock.Pass(elapsed);

        var first = cache.Take("same.test", DnsRecordType.A, 2, "one");
        var second = cache.Take("same.test", DnsRecordType.A, 3, "two");
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void ANameFallsUnderTheRuleThatMatchesIt()
    {
        var names = DnsNames.Build(Plan(Rule("youtube.com")));

        Assert.Equal(1, names.Count);
        Assert.Equal([1L], names.Match("www.youtube.com"));
        Assert.Empty(names.Match("example.com"));
    }

    [Fact]
    public void ARuleThatIsOffMatchesNoName()
    {
        var plan = Plan(Rule("youtube.com") with { IsEnabled = false });

        Assert.Equal(0, DnsNames.Build(plan).Count);
    }

    [Fact]
    public void TheAddressesGoIntoTheSetsOfTheirRules()
    {
        var text = DnsSets.Text(
            [
                new DnsEntry(1, IPAddress.Parse("1.2.3.4")),
                new DnsEntry(1, IPAddress.Parse("5.6.7.8")),
                new DnsEntry(2, IPAddress.Parse("2a02:6b8::1")),
            ],
            TimeSpan.FromMinutes(30));

        Assert.Contains("add element inet amneziageo_rt n1v4 { 1.2.3.4 timeout 1800s, 5.6.7.8 timeout 1800s }", text, StringComparison.Ordinal);
        Assert.Contains("add element inet amneziageo_rt n2v6 { 2a02:6b8::1 timeout 1800s }", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAddressAlreadyOnTheHostIsNotSentAgain()
    {
        var clock = new Clock(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var host = new Ledger();
        var sets = new DnsSets(host, clock);
        var plan = Plan(Rule("youtube.com"));

        sets.Add(1, IPAddress.Parse("1.2.3.4"), TimeSpan.FromMinutes(60));
        sets.Add(1, IPAddress.Parse("1.2.3.4"), TimeSpan.FromMinutes(60));

        Assert.Equal(1, sets.Waiting);
        Assert.Equal(1, await sets.FlushAsync(plan, TimeSpan.FromMinutes(60), CancellationToken.None));
        Assert.Equal(1, sets.Added);
        Assert.Contains("n1v4", host.Ruleset, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAddressOfARuleThatIsGoneIsDropped()
    {
        var sets = new DnsSets(new Ledger());
        sets.Add(9, IPAddress.Parse("1.2.3.4"), TimeSpan.FromMinutes(60));

        Assert.Equal(0, await sets.FlushAsync(Plan(Rule("youtube.com")), TimeSpan.FromMinutes(60), CancellationToken.None));
    }

    [Fact]
    public void AResolverThatIsOffLeavesTheRulesetAsItWas()
    {
        var plan = Plan(Rule("youtube.com"));
        var text = RouteRuleset.Text(plan);

        Assert.Empty(RouteRuleset.Guard(plan));
        Assert.DoesNotContain("chain resolve", text, StringComparison.Ordinal);
        Assert.Equal("table inet amneziageo_dns\ndelete table inet amneziageo_dns\n", RouteRuleset.Guarding(plan));
    }

    [Fact]
    public void AResolverThatIsOnTakesTheQuestionsOfTheClients()
    {
        var text = RouteRuleset.Text(Plan(Rule("youtube.com"), On));

        Assert.Contains("chain resolve", text, StringComparison.Ordinal);
        Assert.Contains("type nat hook prerouting priority dstnat", text, StringComparison.Ordinal);
        Assert.Contains("meta l4proto { tcp, udp } th dport 53 redirect to :5300", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheClientsAreKeptOffTheNameServersOfTheirOwn()
    {
        var guard = RouteRuleset.Guarding(Plan(Rule("youtube.com"), On));

        Assert.Contains("meta nfproto ipv4 meta l4proto { tcp, udp } th dport 853 jump refuse", guard, StringComparison.Ordinal);
        Assert.Contains("ip daddr @doh4 meta l4proto { tcp, udp } th dport 443 jump refuse", guard, StringComparison.Ordinal);
        Assert.Contains("add element inet amneziageo_dns doh4 { 1.0.0.1, 1.1.1.1, ", guard, StringComparison.Ordinal);
        Assert.Contains("set doh6", guard, StringComparison.Ordinal);
    }

    [Fact]
    public void AServerWhoseRulesGoByRangesAloneLaysNoGuard()
    {
        var plan = Plan(Rule("77.88.8.0/24"), On);
        var text = RouteRuleset.Text(plan);

        Assert.Empty(RouteRuleset.Guard(plan));
        Assert.DoesNotContain("doh4", text, StringComparison.Ordinal);
        Assert.Contains("chain resolve", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AServerWithNoRulesLaysNoGuard()
    {
        var plan = RoutePlan.Build([], Ways, GeoIndex.Load([], new MemoryGeoFiles()), ["awg1"], On);

        Assert.Empty(RouteRuleset.Guard(plan));
        Assert.Contains("chain resolve", RouteRuleset.Text(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void ARuleByNameThatIsTurnedOffBringsNoGuard()
    {
        var plan = Plan(Rule("youtube.com") with { IsEnabled = false }, On);

        Assert.Empty(RouteRuleset.Guard(plan));
    }

    [Fact]
    public void ABasicListByNameBringsTheGuards()
    {
        var basic = new RouteBasic { Block = ["ads.example.com"] };
        var plan = RoutePlan.Build([], Ways, GeoIndex.Load([], new MemoryGeoFiles()), ["awg1"], On, basic: basic);

        Assert.Contains("meta nfproto ipv4 meta l4proto { tcp, udp } th dport 853 jump refuse", RouteRuleset.Guard(plan));
        Assert.Contains("set doh4", RouteRuleset.Guarding(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void TheAddressesOfARuleLiveAsLongAsTheSettingsSay()
    {
        var text = RouteRuleset.Text(Plan(Rule("youtube.com"), On with { NameMinutes = 15 }));

        Assert.Contains("timeout 15m", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAnswerGoesBackOnceItsAddressesAreInTheSets()
    {
        var host = new Ledger();
        var sets = new DnsSets(host);
        var plan = Plan(Rule("youtube.com"));
        var resolver = Resolver(sets, plan, ct => sets.FlushAsync(plan, On.NameLifetime, ct));

        var answer = await resolver.AnswerAsync(DnsBuilder.Question(3, "www.youtube.com"), false, CancellationToken.None);

        Assert.NotNull(answer);
        Assert.Equal(0, sets.Waiting);
        Assert.Contains("add element inet amneziageo_rt n1v4 { 1.2.3.4 timeout 300s }", host.Ruleset, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAddressAlreadyInTheSetsDoesNotHoldTheAnswer()
    {
        var host = new Ledger();
        var sets = new DnsSets(host);
        var plan = Plan(Rule("youtube.com"));
        var resolver = Resolver(sets, plan, ct => sets.FlushAsync(plan, On.NameLifetime, ct));

        await resolver.AnswerAsync(DnsBuilder.Question(3, "www.youtube.com"), false, CancellationToken.None);
        await resolver.AnswerAsync(DnsBuilder.Question(4, "www.youtube.com"), false, CancellationToken.None);

        Assert.Equal(1, host.Steps.Count(step => step == "firewall"));
    }

    [Fact]
    public async Task AnAnswerWaitsForTheSetsNoLongerThanHalfASecond()
    {
        var sets = new DnsSets(new Ledger());
        var resolver = Resolver(sets, Plan(Rule("youtube.com")), _ => new TaskCompletionSource().Task);

        var answer = await resolver
            .AnswerAsync(DnsBuilder.Question(3, "www.youtube.com"), false, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(answer);
    }

    [Fact]
    public async Task TheAddressesGoToTheHostInTheSameStepAsTheRules()
    {
        var clock = new Clock(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var host = new Ledger();
        var sets = new DnsSets(host, clock, 1);
        var plan = Plan(Rule("youtube.com"));
        sets.Add(1, IPAddress.Parse("1.2.3.4"), TimeSpan.FromMinutes(60));
        clock.Pass(TimeSpan.FromMinutes(1));
        sets.Add(1, IPAddress.Parse("5.6.7.8"), TimeSpan.FromMinutes(60));
        await sets.FlushAsync(plan, TimeSpan.FromMinutes(60), CancellationToken.None);

        clock.Pass(TimeSpan.FromMinutes(10));

        Assert.Equal(2, await sets.LayAsync(RouteRuleset.Text(plan), plan, CancellationToken.None));
        Assert.StartsWith("table inet amneziageo_rt\n", host.Ruleset, StringComparison.Ordinal);
        Assert.Contains("}\nadd element inet amneziageo_rt n1v4 { ", host.Ruleset, StringComparison.Ordinal);
        Assert.Contains("1.2.3.4 timeout 2940s", host.Ruleset, StringComparison.Ordinal);
        Assert.Contains("5.6.7.8 timeout 3000s", host.Ruleset, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAddressWhoseTimeRanOutOrWhoseRuleIsGoneDoesNotComeBack()
    {
        var clock = new Clock(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var host = new Ledger();
        var sets = new DnsSets(host, clock, 1);
        sets.Add(9, IPAddress.Parse("5.6.7.8"), TimeSpan.FromMinutes(600));
        sets.Add(1, IPAddress.Parse("1.2.3.4"), TimeSpan.FromMinutes(60));
        clock.Pass(TimeSpan.FromMinutes(1));
        sets.Add(1, IPAddress.Parse("9.9.9.9"), TimeSpan.FromMinutes(60));

        clock.Pass(TimeSpan.FromMinutes(61));

        Assert.Equal(0, await sets.LayAsync("rules\n", Plan(Rule("youtube.com")), CancellationToken.None).ConfigureAwait(false));
        Assert.Equal("rules\n", host.Ruleset);
    }

    [Fact]
    public async Task TheAddressesTheHostHeldComeBackAfterAStart()
    {
        var host = new Ledger();
        host.Tables[RouteRuleset.TableName] = HostSets;
        var sets = new DnsSets(host, new Clock(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero)));

        var laid = await sets.LayAsync("rules\n", Plan(Rule("youtube.com")), CancellationToken.None);

        Assert.Equal(2, laid);
        Assert.Contains("add element inet amneziageo_rt n1v4 { 1.2.3.4 timeout 3000s }", host.Ruleset, StringComparison.Ordinal);
        Assert.Contains("add element inet amneziageo_rt n1v6 { 2a02:6b8::1 timeout 100s }", host.Ruleset, StringComparison.Ordinal);
        Assert.DoesNotContain("5.6.7.8", host.Ruleset, StringComparison.Ordinal);
        Assert.DoesNotContain("9.9.9.0", host.Ruleset, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AConfirmedAddressCanExtendTheRemainingHostTimeout()
    {
        var clock = new Clock(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var host = new Ledger();
        host.Tables[RouteRuleset.TableName] = HostSets;
        var sets = new DnsSets(host, clock);
        await sets.LayAsync("rules\n", Plan(Rule("youtube.com")), CancellationToken.None);

        var early = sets.Add(1, IPAddress.Parse("1.2.3.4"), TimeSpan.FromMinutes(60));
        clock.Pass(TimeSpan.FromMinutes(31));
        var late = sets.Add(1, IPAddress.Parse("1.2.3.4"), TimeSpan.FromMinutes(60));

        Assert.True(early);
        Assert.True(late);
    }

    [Fact]
    public async Task TheHostIsReadBackOnceAndAnAnswerItCannotReadIsLeftAside()
    {
        var host = new Ledger();
        host.Tables[RouteRuleset.TableName] = "{ not json";
        var sets = new DnsSets(host);
        var plan = Plan(Rule("youtube.com"));

        await sets.LayAsync("rules\n", plan, CancellationToken.None);
        await sets.LayAsync("rules\n", plan, CancellationToken.None);

        Assert.Equal(1, host.Steps.Count(step => step == "read amneziageo_rt"));
        Assert.Equal("rules\n", host.Ruleset);
    }

    [Fact]
    public async Task OldAddressesWithoutAnExpiryStayOutOfTheRules()
    {
        var clock = new Clock(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var host = new Ledger();
        var sets = new DnsSets(host, clock);
        var plan = Plan(Rule("youtube.com"));
        var stood = new DnsStanding(1, IPAddress.Parse("1.2.3.4"), clock.GetUtcNow() - TimeSpan.FromDays(1));

        sets.Restore([stood], TimeSpan.FromMinutes(60));
        var laid = await sets.LayAsync(RouteRuleset.Text(plan), plan, CancellationToken.None);

        Assert.Equal(0, laid);
        Assert.DoesNotContain("1.2.3.4", host.Ruleset, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAddressIsNeverRenewedWithoutConfirmation()
    {
        var clock = new Clock(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var host = new Ledger();
        var sets = new DnsSets(host, clock);
        var plan = Plan(Rule("youtube.com"));
        sets.Add(1, IPAddress.Parse("1.2.3.4"), TimeSpan.FromMinutes(60));
        await sets.FlushAsync(plan, TimeSpan.FromMinutes(60), CancellationToken.None);

        clock.Pass(TimeSpan.FromMinutes(31));
        var sent = await sets.FlushAsync(plan, TimeSpan.FromMinutes(60), CancellationToken.None);

        Assert.Equal(0, sent);
        Assert.Equal(1, host.Steps.Count(step => step == "firewall"));
        Assert.Equal("add element inet amneziageo_rt n1v4 { 1.2.3.4 timeout 3600s }\n", host.Ruleset);
    }

    [Fact]
    public void TheAddressesOfARuleThatIsGoneDoNotStand()
    {
        var clock = new Clock(new DateTimeOffset(2026, 9, 7, 12, 0, 0, TimeSpan.Zero));
        var sets = new DnsSets(new Ledger(), clock);
        sets.Add(1, IPAddress.Parse("1.2.3.4"), TimeSpan.FromMinutes(60));
        sets.Add(9, IPAddress.Parse("5.6.7.8"), TimeSpan.FromMinutes(60));

        var standing = sets.Standings(Plan(Rule("youtube.com")));

        Assert.Single(standing);
        Assert.Equal(1L, standing[0].Rule);
        Assert.Equal("1.2.3.4", standing[0].Address.ToString());
        Assert.Equal(clock.GetUtcNow(), standing[0].Seen);
    }

    private const string HostSets = """
        {"nftables": [{"metainfo": {"json_schema_version": 1}}, {"table": {"family": "inet", "name": "amneziageo_rt"}},
        {"set": {"family": "inet", "name": "n1v4", "table": "amneziageo_rt", "type": "ipv4_addr", "flags": ["timeout"], "timeout": 3600, "elem": [{"elem": {"val": "1.2.3.4", "timeout": 3600, "expires": 3000}}]}},
        {"set": {"family": "inet", "name": "n1v6", "table": "amneziageo_rt", "type": "ipv6_addr", "flags": ["timeout"], "timeout": 3600, "elem": [{"elem": {"val": "2a02:6b8::1", "expires": 100}}]}},
        {"set": {"family": "inet", "name": "n9v4", "table": "amneziageo_rt", "type": "ipv4_addr", "flags": ["timeout"], "timeout": 3600, "elem": [{"elem": {"val": "5.6.7.8", "timeout": 3600, "expires": 3000}}]}},
        {"set": {"family": "inet", "name": "r1v4", "table": "amneziageo_rt", "type": "ipv4_addr", "flags": ["interval"], "elem": [{"prefix": {"addr": "9.9.9.0", "len": 24}}]}}]}
        """;

    private static RouteRule Rule(string target) =>
        RouteDefaults.Fresh("rule") with { Id = 1, Action = RouteAction.Out, Outbound = "direct", Targets = [target] };

    private static RoutePlan Plan(RouteRule rule, DnsSettings? dns = null) =>
        RoutePlan.Build([rule], Ways, GeoIndex.Load([], new MemoryGeoFiles()), ["awg1"], dns);

    private static DnsResolver Resolver(DnsSets sets, RoutePlan plan, Func<CancellationToken, Task> land) =>
        new(new Book("1.2.3.4"), new DnsCache(16), sets, () => plan, On, new DnsState(), land);

    private sealed class Book(string address) : IDnsUpstream
    {
        public Task<byte[]?> AskAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct)
        {
            var asked = DnsMessage.Read(question.Span)!;
            var told = new Told(asked.Question, asked.Type, 300, address);

            return Task.FromResult<byte[]?>(DnsBuilder.Answer(asked.Id, asked.Question, asked.Type, told));
        }
    }
}
