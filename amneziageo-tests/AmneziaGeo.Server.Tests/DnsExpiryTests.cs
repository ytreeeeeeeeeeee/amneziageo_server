using System.Net;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Route;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Tests;

public sealed class DnsExpiryTests
{
    private static readonly IPAddress Old = IPAddress.Parse("192.0.2.1");
    private static readonly IPAddress New = IPAddress.Parse("192.0.2.2");
    private static readonly IPAddress Six = IPAddress.Parse("2001:db8::1");
    private static readonly RoutePlan Plan = RoutePlan.Build(
        [RouteDefaults.Fresh("test") with { Id = 1, Action = RouteAction.Direct, Targets = ["example.org"] }],
        RouteWays.None.Outbounds, GeoIndex.Load([], new MemoryGeoFiles()), ["awg1"], DnsDefaults.Fresh);

    private readonly Clock _time = new(DateTimeOffset.UnixEpoch);
    private readonly Source _source = new();
    private readonly Ledger _host = new();

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 0)]
    [InlineData(5, 60)]
    public async Task ShortAnswersNeverAcquireAMinimumLifetime(int ttl, int minimum)
    {
        var (resolver, sets) = Create(DnsDefaults.Fresh with { MinTtl = minimum });
        _source.Ttl = (uint)ttl;
        Assert.Equal((uint)ttl, (await AskAsync(resolver).ConfigureAwait(false)).Lifetime);
        _source.Address = New;
        _time.Pass(TimeSpan.FromSeconds(ttl + 1));
        Assert.Equal(New, (await AskAsync(resolver).ConfigureAwait(false)).Addresses.Single());
        Assert.False(sets.Holds(1, Old));
        Assert.True(sets.Holds(1, New));
        Assert.Equal(2, _source.Calls);
    }

    [Fact]
    public async Task OnlyTheRequestedFamilyExpiresAndOtherNamesKeepSharedRoutes()
    {
        var (resolver, sets) = Create();
        await AskAsync(resolver).ConfigureAwait(false);
        _source.Ttl = 600;
        await AskAsync(resolver, kind: DnsRecordType.Aaaa).ConfigureAwait(false);
        await AskAsync(resolver, "b.example.org").ConfigureAwait(false);
        _source.Address = New;
        _time.Pass(TimeSpan.FromSeconds(299));
        var last = await AskAsync(resolver).ConfigureAwait(false);
        Assert.Equal(1u, last.Lifetime);
        Assert.Equal(Old, last.Addresses.Single());
        _time.Pass(TimeSpan.FromSeconds(1));
        Assert.Equal(New, (await AskAsync(resolver).ConfigureAwait(false)).Addresses.Single());
        Assert.Equal(Six, (await AskAsync(resolver, kind: DnsRecordType.Aaaa).ConfigureAwait(false)).Addresses.Single());
        Assert.Equal(Old, (await AskAsync(resolver, "b.example.org").ConfigureAwait(false)).Addresses.Single());
        Assert.Equal(4, _source.Calls);
        Assert.True(sets.Holds(1, Old));
        _time.Pass(TimeSpan.FromSeconds(300));
        Assert.False(sets.Holds(1, Old));
        Assert.False(sets.Holds(1, Six));
        Assert.True(sets.Holds(1, New));
        _time.Pass(TimeSpan.FromDays(1));
        Assert.Empty(sets.Standings(Plan));
        Assert.Equal(0, await sets.FlushAsync(Plan, Plan.Dns.NameLifetime, default).ConfigureAwait(false));
        Assert.Equal(0, await sets.LayAsync("rules", Plan, default).ConfigureAwait(false));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public async Task ATransientFailureCannotProlongTheReserve(int failure)
    {
        var (resolver, _) = Create();
        await AskAsync(resolver).ConfigureAwait(false);
        _time.Pass(TimeSpan.FromSeconds(300));
        _source.Code = failure;
        var reserve = await AskAsync(resolver).ConfigureAwait(false);
        Assert.Equal(Old, reserve.Addresses.Single());
        Assert.Equal(0u, reserve.Lifetime);
        _time.Pass(TimeSpan.FromSeconds(59));
        Assert.Equal(0u, (await AskAsync(resolver).ConfigureAwait(false)).Lifetime);
        _time.Pass(TimeSpan.FromSeconds(1));
        Assert.Equal(2, (await AskAsync(resolver).ConfigureAwait(false)).Code);
        _source.Code = 0;
        _source.Address = New;
        Assert.Equal(New, (await AskAsync(resolver).ConfigureAwait(false)).Addresses.Single());
        Assert.Equal(5, _source.Calls);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(0)]
    public async Task ADefinitiveNegativeAnswerClearsTheReserve(int code)
    {
        var (resolver, _) = Create();
        await AskAsync(resolver).ConfigureAwait(false);
        _time.Pass(TimeSpan.FromSeconds(300));
        _source.Code = code;
        _source.Empty = true;
        Assert.Empty((await AskAsync(resolver).ConfigureAwait(false)).Addresses);
        _source.Code = -1;
        Assert.Equal(2, (await AskAsync(resolver).ConfigureAwait(false)).Code);
    }

    [Fact]
    public async Task AnAliasBoundsTheAnswerAndTheWarmedRoute()
    {
        var (resolver, sets) = Create();
        _source.Alias = true;
        var first = await AskAsync(resolver).ConfigureAwait(false);
        Assert.All(first.Answers, item => Assert.Equal(5u, item.Ttl));
        var warm = await DnsWarm.AskAsync(_source, [new DnsWarmName(1, "a.example.org")], default, time: _time).ConfigureAwait(false);
        Assert.Equal(2, warm.Count);
        Assert.All(warm, entry => Assert.Equal(5u, entry.Ttl));
        _time.Pass(TimeSpan.FromSeconds(4));
        var last = await AskAsync(resolver).ConfigureAwait(false);
        Assert.All(last.Answers, item => Assert.Equal(1u, item.Ttl));
        _time.Pass(TimeSpan.FromSeconds(1));
        Assert.False(sets.Holds(1, Old));
    }

    [Fact]
    public async Task AStandInKeepsItsSlotButCannotRestoreAnExpiredTarget()
    {
        var stand = new DnsStandIns(_time);
        var (resolver, _) = Create(stand: stand);
        var slot = (await AskAsync(resolver).ConfigureAwait(false)).Addresses.Single();
        Assert.Equal(Old, stand.Real(slot));
        _time.Pass(TimeSpan.FromSeconds(299));
        Assert.Equal(1u, (await AskAsync(resolver).ConfigureAwait(false)).Lifetime);
        var rows = stand.Held();
        _time.Pass(TimeSpan.FromSeconds(1));
        var after = new DnsStandIns(_time);
        after.Restore(rows);
        Assert.Null(after.Real(slot));
        Assert.Empty(after.Lay());
        Assert.Null(stand.Real(slot));
        _source.Address = New;
        Assert.Equal(slot, (await AskAsync(resolver).ConfigureAwait(false)).Addresses.Single());
        Assert.Equal(New, stand.Real(slot));
    }

    [Fact]
    public async Task RestartRestoresOnlyRemainingSecondsFromSqlite()
    {
        using var bench = new Bench();
        var (resolver, sets) = Create();
        await AskAsync(resolver).ConfigureAwait(false);
        await bench.Standings.SaveAsync(sets.Standings(Plan), default).ConfigureAwait(false);
        var saved = await bench.Standings.ListAsync(default).ConfigureAwait(false);
        _time.Pass(TimeSpan.FromSeconds(295));
        var restored = new DnsSets(_host, _time);
        restored.Restore(saved, Plan.Dns.NameLifetime);
        await restored.FlushAsync(Plan, Plan.Dns.NameLifetime, default).ConfigureAwait(false);
        Assert.Contains("192.0.2.1 timeout 5s", _host.Ruleset, StringComparison.Ordinal);
        _time.Pass(TimeSpan.FromSeconds(5));
        restored.Restore(saved, Plan.Dns.NameLifetime);
        Assert.Empty(restored.Standings(Plan));
    }

    [Fact]
    public async Task UpgradeRetainsTheStandInSlotWithoutTrustingLegacyAddresses()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options);
        await db.Database.OpenConnectionAsync().ConfigureAwait(false);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261213090000_FederationServiceResults").ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Standings(RuleId, Address, SeenUtc) VALUES (1, '192.0.2.1', '2026-12-01 01:00:00+00:00');
            INSERT INTO StandIns(Name, Address, Real, SeenUtc) VALUES ('a.example.org','198.19.0.8','192.0.2.1','2026-12-01 01:00:00+00:00');
            """).ConfigureAwait(false);
        await migrator.MigrateAsync().ConfigureAwait(false);
        var sets = new DnsSets(_host);
        sets.Restore(await new DnsStandingStore(db).ListAsync(default).ConfigureAwait(false), Plan.Dns.NameLifetime);
        Assert.Empty(sets.Standings(Plan));
        var stand = new DnsStandIns();
        stand.Restore(await new StandInStore(db).ListAsync(default).ConfigureAwait(false));
        Assert.Empty(stand.Lay());
        Assert.Equal(IPAddress.Parse("198.19.0.8"), stand.Take("a.example.org", [New], out _));
    }

    [Fact]
    public async Task MaximumTtlCapsBothTheWireAnswerAndTheRoute()
    {
        var (resolver, sets) = Create(DnsDefaults.Fresh with { MaxTtl = 20 });
        Assert.Equal(20u, (await AskAsync(resolver).ConfigureAwait(false)).Lifetime);
        Assert.Contains("timeout 20s", _host.Ruleset, StringComparison.Ordinal);
        _time.Pass(TimeSpan.FromSeconds(20));
        Assert.False(sets.Holds(1, Old));
        _source.Address = New;
        Assert.Equal(New, (await AskAsync(resolver).ConfigureAwait(false)).Addresses.Single());
    }

    [Fact]
    public void StandInMapUsesOnlyTheRemainingLifetime()
    {
        var stand = new DnsStandIns(_time);
        var slot = stand.Take("a.example.org", [Old], out _, lifetime: TimeSpan.FromSeconds(30));
        _time.Pass(TimeSpan.FromSeconds(25));
        Assert.Contains($"{slot} timeout 5s : {Old}", stand.Lay(), StringComparison.Ordinal);
        stand.Take("a.example.org", [Old], out var waiting, lifetime: TimeSpan.FromSeconds(20));
        Assert.True(waiting);
        var refresh = stand.Changes();
        Assert.Equal($"add element inet amneziageo_rt stand {{ {slot} timeout 5s : {Old} }}\n"
            + $"delete element inet amneziageo_rt stand {{ {slot} }}\n"
            + $"add element inet amneziageo_rt stand {{ {slot} timeout 20s : {Old} }}\n", refresh);
        var originalRemaining = TimeSpan.FromSeconds(5);
        _time.Pass(originalRemaining);
        var held = stand.Real(slot);
        var unchanged = stand.Changes();
        Assert.Equal(Old, held);
        Assert.Empty(unchanged);
        var renewedRemaining = TimeSpan.FromSeconds(15);
        _time.Pass(renewedRemaining);
        var expired = stand.Real(slot);
        var clearing = stand.Changes();
        var finished = stand.Changes();
        var empty = stand.Lay();
        Assert.Null(expired);
        Assert.Contains($"delete element inet amneziageo_rt stand {{ {slot} }}\n", clearing, StringComparison.Ordinal);
        Assert.Empty(finished);
        Assert.Empty(empty);
    }

    [Fact]
    public void StandInReplacementClearsThePreviouslyInstalledTargetAfterItsExpiry()
    {
        var stand = new DnsStandIns(_time);
        var shortLife = TimeSpan.FromSeconds(1);
        var lifetime = TimeSpan.FromSeconds(10);
        var slot = stand.Take("a.example.org", [Old], out _, lifetime: shortLife);
        stand.Lay();
        _time.Pass(shortLife);
        var replaced = stand.Take("a.example.org", [New], out var waiting, lifetime: lifetime);
        Assert.True(waiting);
        Assert.Equal(slot, replaced);

        var text = stand.Changes();
        Assert.Equal($"add element inet amneziageo_rt stand {{ {slot} timeout 1s : {Old} }}\n"
            + $"delete element inet amneziageo_rt stand {{ {slot} }}\n"
            + $"add element inet amneziageo_rt stand {{ {slot} timeout 10s : {New} }}\n", text);
        var real = stand.Real(slot);
        var unchanged = stand.Changes();
        Assert.Equal(New, real);
        Assert.Empty(unchanged);
    }

    private (DnsResolver Resolver, DnsSets Sets) Create(DnsSettings? settings = null, DnsStandIns? stand = null)
    {
        var sets = new DnsSets(_host, _time, standIns: stand);
        var plan = Plan with { StandIns = stand is not null };
        var resolver = new DnsResolver(_source, new DnsCache(32, _time), sets, () => plan, settings ?? DnsDefaults.Fresh,
            new DnsState(), ct => sets.FlushAsync(plan, plan.Dns.NameLifetime, ct), standIns: stand,
            standing: _ => new DomainMatcher(plan.Legs[0].Domains));

        return (resolver, sets);
    }

    private static async Task<DnsMessage> AskAsync(DnsResolver resolver, string name = "a.example.org", DnsRecordType kind = DnsRecordType.A)
    {
        var packet = DnsQuestion.Packet(name, kind, DnsQuestion.Id());
        var reply = await resolver.AnswerAsync(packet, false, IPAddress.Loopback, default).ConfigureAwait(false);

        return DnsMessage.Read(reply)!;
    }

    private sealed class Source : IDnsUpstream
    {
        public IPAddress Address { get; set; } = Old;
        public uint Ttl { get; set; } = 300;
        public int Code { get; set; }
        public bool Empty { get; set; }
        public bool Alias { get; set; }
        public int Calls { get; private set; }

        public Task<byte[]?> AskAsync(ReadOnlyMemory<byte> packet, bool stream, CancellationToken ct)
        {
            Calls++;
            if (Code != 0 || Empty)
            {
                return Task.FromResult(Code < 0 ? null : DnsMessage.Refusal(packet.Span, Code));
            }

            var q = DnsMessage.Read(packet.Span)!;
            var target = Alias ? "alias.example.org" : q.Question;
            var ip = q.Type == DnsRecordType.Aaaa ? Six : Address;
            var record = new Told(target, q.Type, Ttl, ip.ToString());
            var records = Alias ? new[] { new Told(q.Question, DnsRecordType.Cname, 5, target), record } : [record];

            return Task.FromResult<byte[]?>(DnsBuilder.Answer(q.Id, q.Question, q.Type, records));
        }
    }
}
