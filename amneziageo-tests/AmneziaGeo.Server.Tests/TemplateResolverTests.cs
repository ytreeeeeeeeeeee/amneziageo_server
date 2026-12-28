using System.Net;
using System.Net.Sockets;
using AmneziaGeo.Server.Api.Clients;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Template;

#pragma warning disable xUnit1030

namespace AmneziaGeo.Server.Tests;

public class TemplateResolverTests
{
    [Fact]
    public async Task NetworksStayAndNamesTurnIntoTheirAddresses()
    {
        var book = new NameBook(new() { ["example.com"] = ["93.184.216.34", "2606:2800:220:1:248:1893:25c8:1946"] });

        var found = await new TemplateResolver(book).ResolveAsync(
            ["10.0.0.0/8", "1.2.3.4", "example.com"],
            Index(),
            CancellationToken.None);

        Assert.Equal(
            ["1.2.3.4/32", "10.0.0.0/8", "93.184.216.34/32", "2606:2800:220:1:248:1893:25c8:1946/128"],
            found.AllowedIps);
        Assert.Empty(found.Missed);
    }

    [Fact]
    public async Task AGeoKeyGivesItsRangesAndTheAddressesOfItsNames()
    {
        var book = new NameBook(new() { ["yandex.ru"] = ["77.88.8.8"], ["ya.ru"] = ["87.250.250.242"] });

        var found = await new TemplateResolver(book).ResolveAsync(
            ["geoip:ru", "geosite:yandex"],
            Index(),
            CancellationToken.None);

        Assert.Equal(["77.88.8.0/24", "87.250.250.242/32"], found.AllowedIps);
        Assert.Empty(found.Missed);
    }

    [Fact]
    public async Task AnEntryThatGivesNothingIsMissed()
    {
        var found = await new TemplateResolver(new NameBook(new())).ResolveAsync(
            ["geoip:zz", "10.0.0.0/8", "geosite:none", "nowhere.example"],
            Index(),
            CancellationToken.None);

        Assert.Equal(["10.0.0.0/8"], found.AllowedIps);
        Assert.Equal(["geoip:zz", "geosite:none", "nowhere.example"], found.Missed);
    }

    [Fact]
    public async Task EveryEntryTellsWhatItGaveAndTheWholeIsFolded()
    {
        var book = new NameBook(new() { ["example.com"] = ["10.1.2.3"] });

        var found = await new TemplateResolver(book).ResolveAsync(
            ["cidr:10.0.0.0/8", "domain:example.com"],
            Index(),
            CancellationToken.None);

        Assert.Equal(["10.0.0.0/8"], found.AllowedIps);
        Assert.Equal(["cidr:10.0.0.0/8", "domain:example.com"], found.Parts.Select(part => part.Entry));
        Assert.Equal(["10.0.0.0/8"], found.Parts[0].AllowedIps);
        Assert.Equal(["10.1.2.3/32"], found.Parts[1].AllowedIps);
    }

    [Fact]
    public async Task WhatTwoEntriesShareStaysWhenOneOfThemGoes()
    {
        var book = new NameBook(new() { ["example.com"] = ["77.88.8.8"] });
        var resolver = new TemplateResolver(book);

        var both = await resolver.ResolveAsync(["geoip:ru", "example.com"], Index(), CancellationToken.None);
        var one = await resolver.ResolveAsync(["geoip:ru"], Index(), CancellationToken.None);

        Assert.Equal(["77.88.8.0/24"], both.AllowedIps);
        Assert.Equal(["77.88.8.0/24"], one.AllowedIps);
        Assert.Equal(["77.88.8.8/32"], both.Parts[1].AllowedIps);
    }

    [Fact]
    public async Task AStubANameAnswersWithStaysOutAndAPrivateAddressStays()
    {
        var book = new NameBook(new()
        {
            ["musical.ly"] = ["127.0.0.1", "::1"],
            ["tlivecdn.com"] = ["0.0.0.1", "::"],
            ["stub.example"] = ["169.254.1.1", "224.0.0.251", "240.0.0.1", "255.255.255.255", "fe80::1", "ff02::fb"],
            ["mapped.example"] = ["::ffff:127.0.0.10"],
            ["tiktok-row.net"] = ["10.8.28.41", "fc00::1"],
            ["example.com"] = ["93.184.216.34", "2606:2800:220:1:248:1893:25c8:1946"],
        });

        var found = await new TemplateResolver(book).ResolveAsync(
            ["musical.ly", "tlivecdn.com", "stub.example", "mapped.example", "tiktok-row.net", "example.com"],
            Index(),
            CancellationToken.None);

        Assert.Equal(
            ["10.8.28.41/32", "93.184.216.34/32", "2606:2800:220:1:248:1893:25c8:1946/128", "fc00::1/128"],
            found.AllowedIps);
        Assert.Equal(["musical.ly", "tlivecdn.com", "stub.example", "mapped.example"], found.Missed);
    }

    [Fact]
    public async Task ANameIsAskedForBothFamiliesOnce()
    {
        var book = new NameBook(new() { ["yandex.ru"] = ["77.88.8.8"] });

        await new TemplateResolver(book).ResolveAsync(["yandex.ru", "geosite:yandex"], Index(), CancellationToken.None);

        Assert.Equal(["ya.ru A", "ya.ru Aaaa", "yandex.ru A", "yandex.ru Aaaa"], book.Asked.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheSameNameCanUseDifferentResolversInDifferentEntries()
    {
        var defaults = new NameBook(new() { ["yandex.ru"] = ["77.88.8.8"] });
        var manual = new NameBook(new() { ["yandex.ru"] = ["203.0.113.12"] });
        var input = new[] { "yandex.ru", "geosite:yandex", "192.0.2.3/24", "2001:db8::1" };
        var resolver = new TemplateResolver(defaults, entry => entry == "domain:yandex.ru" ? manual : defaults);

        var found = await resolver.ResolveAsync(TemplateAnswers.Entries(input), Index(), CancellationToken.None)
            .ConfigureAwait(false);
        var preview = TemplateAnswers.Preview(found, input);

        Assert.Equal(input, preview.Parts.Select(one => one.Entry));
        Assert.Equal(["203.0.113.12/32"], preview.Parts[0].AllowedIps);
        Assert.Equal(["77.88.8.8/32"], preview.Parts[1].AllowedIps);
        Assert.Equal(["192.0.2.0/24"], preview.Parts[2].AllowedIps);
        Assert.Equal(["2001:db8::1/128"], preview.Parts[3].AllowedIps);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GeoSiteRefreshIsIndependentOfTheLastQuery(bool failureFirst)
    {
        var entries = new[] { "geosite:yandex", "10.0.0.0/8" };
        var book = new NameBook(new() { ["ya.ru"] = ["192.0.2.10"], ["yandex.ru"] = ["192.0.2.11"] });
        var ct = CancellationToken.None;
        var before = await new TemplateResolver(book).ResolveAsync(entries, Index(), ct).ConfigureAwait(false);
        var held = new ClientTemplate { Name = "geo", Entries = entries, AllowedIps = before.AllowedIps, DnsSnapshot = before.Snapshot };
        var ordered = new OrderedAnswers(failureFirst);
        var result = await new TemplateResolver(ordered).ResolveAsync(entries, Index(), false, ct, held).ConfigureAwait(false);

        Assert.Equal(["10.0.0.0/8", "192.0.2.11/32", "192.0.2.20/32"], result.AllowedIps);
        Assert.Equal(["192.0.2.11/32", "192.0.2.20/32"], result.Parts[0].AllowedIps);
        Assert.Empty(result.Missed);
        Assert.Equal(4, result.DnsQueries);
        Assert.Equal(2, result.DnsFailures);
        Assert.Equal(4, ordered.Failures);
        Assert.Equal(2, ordered.Successes);
    }

    [Fact]
    public async Task RetryKeepsTheSuccessfulFamilyAndReplacesOnlyTheFailedOne()
    {
        var entries = new[] { "domain:example.org" };
        var book = new NameBook(new() { ["example.org"] = ["192.0.2.1", "2001:db8::1"] });
        var ct = CancellationToken.None;
        var before = await new TemplateResolver(book).ResolveAsync(entries, Index(), ct).ConfigureAwait(false);
        var held = new ClientTemplate { Name = "names", Entries = entries, DnsSnapshot = before.Snapshot };
        var outage = new FamilyAnswers(2);
        var partial = await new TemplateResolver(outage).ResolveAsync(entries, Index(), false, ct, held).ConfigureAwait(false);
        Assert.Equal(["192.0.2.20/32", "2001:db8::1/128"], partial.AllowedIps);
        Assert.Equal(1, partial.DnsFailures);
        Assert.True(partial.Snapshot!.Retry);

        var temporary = new FamilyAnswers(1);
        var next = await new TemplateResolver(temporary).ResolveAsync(entries, Index(), false, ct, held).ConfigureAwait(false);
        Assert.Equal(["192.0.2.20/32"], next.AllowedIps);
        Assert.Equal(0, next.DnsFailures);
        Assert.False(next.Snapshot!.Retry);
        Assert.Equal(2, temporary.Attempts);
    }

    [Fact]
    public async Task ARemovedEntryAndItsResolverDoNotContributeOldAnswers()
    {
        var manual = new NameBook(new() { ["yandex.ru"] = ["203.0.113.12"] });
        var defaults = new NameBook(new() { ["yandex.ru"] = ["192.0.2.10"], ["ya.ru"] = ["192.0.2.30"] });
        var entries = new[] { "geosite:yandex", "domain:yandex.ru" };
        var held = new ClientTemplate
        {
            Name = "mixed",
            Entries = entries,
            RoutingDns = new TemplateRoutingDns(Overrides: new Dictionary<string, TemplateDnsChoice>
            {
                ["domain:yandex.ru"] = new("system"),
            }),
        };
        var ct = CancellationToken.None;
        var resolver = new TemplateResolver(defaults, entry => entry == "domain:yandex.ru" ? manual : defaults);
        var first = await resolver.ResolveAsync(entries, Index(), false, ct, held).ConfigureAwait(false);
        var changed = TemplateAnswers.Change(new TemplateRequest("mixed", [entries[0]], [], null, null),
            held with { DnsSnapshot = first.Snapshot, AllowedIps = first.AllowedIps });
        var partial = await new TemplateResolver(new NameBook(new() { ["ya.ru"] = ["192.0.2.40"] }))
            .ResolveAsync(changed.Entries, Index(), false, ct, changed).ConfigureAwait(false);
        Assert.Equal(["192.0.2.10/32", "192.0.2.40/32"], partial.AllowedIps);
        Assert.DoesNotContain("203.0.113.12/32", partial.Snapshot!.Answers.Values.SelectMany(one => one));
    }

    [Fact]
    public async Task ChangingTheDnsSourceDoesNotReuseAnUnrelatedAnswer()
    {
        var entries = new[] { "domain:example.org" };
        var first = new ClientTemplate
        {
            Name = "custom",
            Entries = entries,
            RoutingDns = new TemplateRoutingDns(new TemplateDnsChoice("custom", Servers: ["192.0.2.1"])),
        };
        var ct = CancellationToken.None;
        var ready = new TemplateResolver(new NameBook(new() { ["example.org"] = ["192.0.2.10"] }));
        var found = await ready.ResolveAsync(entries, Index(), false, ct, first).ConfigureAwait(false);
        var changed = first with
        {
            DnsSnapshot = found.Snapshot,
            AllowedIps = found.AllowedIps,
            RoutingDns = new TemplateRoutingDns(new TemplateDnsChoice("custom", Servers: ["192.0.2.2"])),
        };
        var failed = await new TemplateResolver(new NameBook(new())).ResolveAsync(entries, Index(), false, ct, changed)
            .ConfigureAwait(false);
        Assert.True(failed.DnsUnavailable);
        Assert.Empty(failed.AllowedIps);
        Assert.Empty(failed.Snapshot!.Answers);
    }

    [Fact]
    public async Task CancellationDoesNotProduceAPartialResult()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync().ConfigureAwait(false);
        var resolver = new TemplateResolver(new NameBook(new()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            resolver.ResolveAsync(["example.org"], Index(), stop.Token)).ConfigureAwait(false);
    }

    private sealed class OrderedAnswers(bool failureFirst) : IDnsUpstream
    {
        private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _failures;
        private int _successes;

        public int Failures => _failures;
        public int Successes => _successes;

        public async Task<byte[]?> AskAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct)
        {
            var asked = DnsMessage.Read(question.Span)!;
            var failure = asked.Question == "yandex.ru";
            if (failure != failureFirst)
            {
                await _first.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            }

            var count = failure ? Interlocked.Increment(ref _failures) : Interlocked.Increment(ref _successes);
            if (failure == failureFirst && count == 2)
            {
                _first.TrySetResult();
            }

            return failure ? null : asked.Type == DnsRecordType.A
                ? DnsMessage.Single(question.Span, IPAddress.Parse("192.0.2.20"), 60)
                : DnsMessage.Empty(question.Span);
        }
    }

    private sealed class FamilyAnswers(int failures) : IDnsUpstream
    {
        public int Attempts { get; private set; }

        public Task<byte[]?> AskAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct) =>
            Task.FromResult<byte[]?>(DnsMessage.Read(question.Span)!.Type == DnsRecordType.A
                ? DnsMessage.Single(question.Span, IPAddress.Parse("192.0.2.20"), 60)
                : ++Attempts <= failures ? DnsMessage.Refusal(question.Span, DnsMessage.ServerFailure)
                : DnsMessage.Empty(question.Span));
    }

    private static GeoIndex Index()
    {
        var files = new MemoryGeoFiles();
        files.Put("ip", GeoBuilder.Ip(("RU", ["77.88.8.0/24"])));
        files.Put("site", GeoBuilder.Site(("YANDEX", ["yandex.ru", "ya.ru"])));

        return GeoIndex.Load(
            [
                new GeoSource { Name = "ip", Kind = GeoKind.Ip, Position = 1 },
                new GeoSource { Name = "site", Kind = GeoKind.Site, Position = 2 },
            ],
            files);
    }

    private sealed class NameBook(Dictionary<string, string[]> book) : IDnsUpstream
    {
        public List<string> Asked { get; } = [];

        public Task<byte[]?> AskAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct)
        {
            var asked = DnsMessage.Read(question.Span)!;
            lock (Asked)
            {
                Asked.Add($"{asked.Question} {asked.Type}");
            }

            if (!book.TryGetValue(asked.Question, out var addresses))
            {
                return Task.FromResult<byte[]?>(null);
            }

            var family = asked.Type == DnsRecordType.A ? AddressFamily.InterNetwork : AddressFamily.InterNetworkV6;
            var fitting = addresses.Select(IPAddress.Parse).Where(address => address.AddressFamily == family).ToArray();

            return Task.FromResult<byte[]?>(Answer(question.Span, asked.Type, fitting));
        }

        private static byte[] Answer(ReadOnlySpan<byte> question, DnsRecordType type, IPAddress[] addresses)
        {
            var packet = new List<byte>(question.ToArray());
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
