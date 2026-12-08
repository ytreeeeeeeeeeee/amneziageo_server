using System.Net;
using System.Net.Sockets;
using AmneziaGeo.Server.Api.Clients;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Template;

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
