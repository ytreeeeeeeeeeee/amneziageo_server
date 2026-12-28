using System.Net;
using System.Net.Http.Headers;
using AmneziaGeo.Server.Api.Geo;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Geo;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public class GeoStoreTests
{
    private static readonly byte[] Database = GeoBuilder.Ip(("RU", ["77.88.8.0/24"]));

    [Fact]
    public async Task AFreshInstallCarriesTheStandardSources()
    {
        using var bench = new Bench();

        var held = await bench.Geo.ListAsync(CancellationToken.None);

        Assert.Equal(GeoDefaults.Sources.Length, held.Count);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], held.Select(source => source.Position));
        Assert.All(held, source => Assert.True(source.IsEnabled));
        Assert.Equal(0, await bench.Geo.SeedAsync(CancellationToken.None));
    }

    [Fact]
    public async Task APanelSeededBeforeGetsTheSourcesThatJoinedInTheirPlacesOnce()
    {
        using var bench = new Bench();
        await SeededBeforeAsync(bench);

        var added = await bench.Geo.SeedAsync(CancellationToken.None);
        var held = await bench.Geo.ListAsync(CancellationToken.None);

        Assert.Equal(3, added);
        Assert.Equal(["zkeenip", "geosite", "geoip", "geosite-ru-only", "geoip-ru-only", "amneziageo", "amneziageo-geosite"], held.Select(source => source.Name));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], held.Select(source => source.Position));
        Assert.Equal(0, await bench.Geo.SeedAsync(CancellationToken.None));
    }

    [Fact]
    public async Task APanelSeededByTheSecondSetGetsTheSourcesOfTheLaterSetsOnce()
    {
        using var bench = new Bench();
        bench.Db.GeoSources.RemoveRange(await bench.Db.GeoSources.Where(source => source.Name.StartsWith("amneziageo")).ToListAsync());
        foreach (var seed in await bench.Db.Seeds.ToListAsync())
        {
            seed.Version = 2;
        }

        await bench.Db.SaveChangesAsync();

        var added = await bench.Geo.SeedAsync(CancellationToken.None);
        var held = await bench.Geo.ListAsync(CancellationToken.None);

        Assert.Equal(2, added);
        Assert.Equal(["zkeenip", "geosite", "geoip", "geosite-ru-only", "geoip-ru-only", "amneziageo", "amneziageo-geosite"], held.Select(source => source.Name));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], held.Select(source => source.Position));
        Assert.Equal(0, await bench.Geo.SeedAsync(CancellationToken.None));
    }

    [Fact]
    public async Task AStandardSourceRemovedByHandIsNotBroughtBack()
    {
        using var bench = new Bench();
        await SeededBeforeAsync(bench, "geoip-ru-only");

        var added = await bench.Geo.SeedAsync(CancellationToken.None);
        var zkeenip = (await bench.Geo.ListAsync(CancellationToken.None))[0];
        await bench.Geo.RemoveAsync(zkeenip.Id, CancellationToken.None);
        var again = await bench.Geo.SeedAsync(CancellationToken.None);

        Assert.Equal(3, added);
        Assert.Equal("zkeenip", zkeenip.Name);
        Assert.Equal(0, again);
        Assert.Equal(["geosite", "geoip", "geosite-ru-only", "amneziageo", "amneziageo-geosite"], (await bench.Geo.ListAsync(CancellationToken.None)).Select(source => source.Name));
    }

    [Fact]
    public async Task AStandardSourceHeldUnderItsAddressIsNotAddedTwice()
    {
        using var bench = new Bench();
        await SeededBeforeAsync(bench);
        var url = GeoDefaults.Sources.Single(source => source.Name == "zkeenip").Url;
        await bench.Geo.AddAsync(Draft("mine", url), CancellationToken.None);

        var added = await bench.Geo.SeedAsync(CancellationToken.None);
        var held = await bench.Geo.ListAsync(CancellationToken.None);

        Assert.Equal(2, added);
        Assert.Single(held, source => source.Url == url);
        Assert.DoesNotContain(held, source => source.Name == "zkeenip");
    }

    [Fact]
    public async Task ASourceThatJoinedGoesInFrontOfTheStandardOneThatFollowsIt()
    {
        using var bench = new Bench();
        await SeededBeforeAsync(bench);
        var mine = await bench.Geo.AddAsync(Draft("mine", "https://example.org/one.dat"), CancellationToken.None);
        for (var step = 0; step < 4; step++)
        {
            await bench.Geo.MoveAsync(mine.Record!.Id, up: true, CancellationToken.None);
        }

        await bench.Geo.SeedAsync(CancellationToken.None);

        Assert.Equal(
            ["mine", "zkeenip", "geosite", "geoip", "geosite-ru-only", "geoip-ru-only", "amneziageo", "amneziageo-geosite"],
            (await bench.Geo.ListAsync(CancellationToken.None)).Select(source => source.Name));
    }

    [Fact]
    public async Task APanelWithEverySourceRemovedStaysEmpty()
    {
        using var bench = new Bench();
        foreach (var source in await bench.Geo.ListAsync(CancellationToken.None))
        {
            await bench.Geo.RemoveAsync(source.Id, CancellationToken.None);
        }

        Assert.Equal(0, await bench.Geo.SeedAsync(CancellationToken.None));
        Assert.Empty(await bench.Geo.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RestoreRecreatesAndResetsOnlyStandardSources()
    {
        using var bench = new Bench();
        var ct = CancellationToken.None;
        var geo = bench.Geo;
        var initial = await geo.ListAsync(ct).ConfigureAwait(false);
        var ip = initial.Single(source => source.Name == "amneziageo");
        var site = initial.Single(source => source.Name == "amneziageo-geosite");
        Assert.True((await geo.ChangeAsync(ip.Id, ip with { Name = "renamed", Url = "https://example.net/ip.dat", IsEnabled = false }, ct)
            .ConfigureAwait(false)).IsOk);
        Assert.True((await geo.RemoveAsync(site.Id, ct).ConfigureAwait(false)).IsOk);
        var mine = (await geo.AddAsync(Draft(site.Name, "https://example.net/mine.dat"), ct).ConfigureAwait(false)).Record!;
        await bench.GeoFiles.WriteAsync(mine.Name, Database, ct).ConfigureAwait(false);

        var restored = await geo.RestoreDefaultsAsync(ct).ConfigureAwait(false);
        var again = await geo.RestoreDefaultsAsync(ct).ConfigureAwait(false);
        var after = await geo.ListAsync(ct).ConfigureAwait(false);
        Assert.Equal(GeoDefaults.Sources.Length, restored.Count);
        Assert.Equal(restored.Select(source => source.Id), again.Select(source => source.Id));
        Assert.Contains(after, source => source.Id == ip.Id && source.Name == ip.Name && source.Url == ip.Url && source.IsEnabled);
        Assert.Single(after, source => source.Url == site.Url && source.Id != mine.Id && source.IsEnabled);
        Assert.Equal(mine, Assert.Single(after, source => source.Id == mine.Id));
        using var file = bench.GeoFiles.OpenRead(mine.Name);
        Assert.NotNull(file);
    }

    [Fact]
    public async Task TheServiceOffersAndServesOnlyProjectDatabases()
    {
        using var bench = new Bench();
        var ct = CancellationToken.None;
        var source = (await bench.Geo.ListAsync(ct)).Single(one => one.Name == "amneziageo");
        await bench.GeoFiles.WriteAsync(source.Name, Database, ct);
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Database));
        await bench.Geo.StampAsync(source.Id,
            new GeoDownload(true, bench.Clock.Now, sha, 1, Database.Length, string.Empty, string.Empty), ct);
        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(bench.Geo)
            .AddSingleton<AmneziaGeo.Server.Geo.Files.IGeoFileStore>(bench.GeoFiles)
            .BuildServiceProvider();
        using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("vpn.example.net", 8443);
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/geo-data/geoip.dat";
        context.Response.Body = body;

        Assert.Equal("https://vpn.example.net:8443/api/geo-data/geoip.dat", GeoDelivery.Address(context.Request, source));
        Assert.Null(GeoDelivery.Address(context.Request, source with { Url = "https://example.net/custom.dat" }));
        var inside = new DefaultHttpContext();
        inside.Request.Host = new HostString("10.8.0.1", 443);
        inside.Request.Scheme = "http";
        Assert.Null(GeoDelivery.Address(inside.Request, source with { Sha256 = sha }));
        Assert.Equal("http://10.8.0.1:443/api/geo-data/geoip.dat",
            GeoDelivery.Address(inside.Request, source with { Sha256 = sha }, inside: true));

        await GeoDelivery.WriteAsync(context, services);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(Database, body.ToArray());
        Assert.Equal($"\"{sha}\"", context.Response.Headers.ETag.ToString());

        var check = new DefaultHttpContext { RequestServices = services };
        check.Request.Scheme = "https";
        check.Request.Method = HttpMethods.Get;
        check.Request.Path = context.Request.Path;
        check.Request.Headers.IfNoneMatch = context.Response.Headers.ETag;
        await GeoDelivery.WriteAsync(check, services);
        Assert.Equal(StatusCodes.Status304NotModified, check.Response.StatusCode);

        await bench.Geo.ChangeAsync(source.Id, source with { IsEnabled = false }, ct);
        var disabled = new DefaultHttpContext { RequestServices = services };
        disabled.Request.Path = context.Request.Path;
        await GeoDelivery.WriteAsync(disabled, services);
        Assert.Equal(StatusCodes.Status404NotFound, disabled.Response.StatusCode);
    }

    [Fact]
    public async Task ASourceUnderATakenNameOrAddressIsRefused()
    {
        using var bench = new Bench();

        var name = await bench.Geo.AddAsync(Draft("geoip", "https://example.org/one.dat"), CancellationToken.None);
        var url = await bench.Geo.AddAsync(Draft("mine", GeoDefaults.Sources[0].Url), CancellationToken.None);
        var bad = await bench.Geo.AddAsync(Draft("mine", "example.org/two.dat"), CancellationToken.None);

        Assert.Equal(GeoOutcome.NameTaken, name.Outcome);
        Assert.Equal(GeoOutcome.UrlTaken, url.Outcome);
        Assert.Equal(GeoOutcome.Invalid, bad.Outcome);
        Assert.Equal("bad-url", bad.Code);
    }

    [Fact]
    public async Task AnAddedSourceGoesAfterTheOnesAlreadyHeld()
    {
        using var bench = new Bench();

        var added = await bench.Geo.AddAsync(Draft("mine", "https://example.org/one.dat"), CancellationToken.None);

        Assert.True(added.IsOk, added.Message);
        Assert.Equal(GeoDefaults.Sources.Length + 1, added.Record!.Position);
    }

    [Fact]
    public async Task ASourceMovesThroughTheOrderAndStopsAtTheEdge()
    {
        using var bench = new Bench();
        var held = await bench.Geo.ListAsync(CancellationToken.None);
        var second = held[1];

        var up = await bench.Geo.MoveAsync(second.Id, up: true, CancellationToken.None);
        var edge = await bench.Geo.MoveAsync(up.Record!.Id, up: true, CancellationToken.None);

        Assert.Equal(1, up.Record!.Position);
        Assert.Equal(1, edge.Record!.Position);
        Assert.Equal(second.Id, (await bench.Geo.ListAsync(CancellationToken.None))[0].Id);
    }

    [Fact]
    public async Task ARemovedSourceTakesItsFileWithIt()
    {
        using var bench = new Bench();
        var source = (await bench.Geo.ListAsync(CancellationToken.None))[0];
        await bench.GeoFiles.WriteAsync(source.Name, Database, CancellationToken.None);

        await bench.Geo.RemoveAsync(source.Id, CancellationToken.None);

        Assert.Null(bench.GeoFiles.OpenRead(source.Name));
        Assert.DoesNotContain(await bench.Geo.ListAsync(CancellationToken.None), held => held.Id == source.Id);
    }

    [Fact]
    public async Task AChangedAddressDropsWhatWasDownloadedBefore()
    {
        using var bench = new Bench();
        var source = (await bench.Geo.ListAsync(CancellationToken.None))[0];
        await bench.GeoFiles.WriteAsync(source.Name, Database, CancellationToken.None);
        await bench.Geo.StampAsync(
            source.Id,
            new GeoDownload(true, bench.Clock.Now, "abc", 7, Database.Length, "\"one\"", string.Empty),
            CancellationToken.None);

        var changed = await bench.Geo.ChangeAsync(
            source.Id,
            source with { Url = "https://example.org/other.dat" },
            CancellationToken.None);

        Assert.True(changed.IsOk, changed.Message);
        Assert.Null(changed.Record!.UpdatedUtc);
        Assert.Equal(string.Empty, changed.Record.Sha256);
        Assert.Null(bench.GeoFiles.OpenRead(source.Name));
    }

    [Fact]
    public async Task ADownloadIsWrittenDownOnTheSource()
    {
        using var bench = new Bench();
        var source = (await bench.Geo.ListAsync(CancellationToken.None))[0];

        var stamped = await bench.Geo.StampAsync(
            source.Id,
            new GeoDownload(true, bench.Clock.Now, "abc", 12, 345, "\"one\"", "Mon, 07 Sep 2026 00:00:00 GMT"),
            CancellationToken.None);
        var failed = await bench.Geo.FailAsync(source.Id, "the host did not answer", CancellationToken.None);

        Assert.Equal(bench.Clock.Now, stamped.Record!.UpdatedUtc);
        Assert.Equal(12, stamped.Record.EntryCount);
        Assert.Equal("the host did not answer", failed.Record!.LastError);
        Assert.Equal("abc", failed.Record.Sha256);
    }

    [Fact]
    public async Task ADownloadedDatabaseIsStoredWithWhatItHolds()
    {
        var files = new MemoryGeoFiles();
        var answers = new Answers(Database, "\"one\"");
        var downloader = new GeoDownloader(new HttpClient(answers), files);

        var download = await downloader.UpdateAsync(Draft("geoip", "https://example.org/one.dat"), CancellationToken.None);

        Assert.True(download.Changed);
        Assert.Equal(1, download.EntryCount);
        Assert.Equal(Database.Length, download.Size);
        Assert.Equal("\"one\"", download.ETag);
        Assert.True(files.Has("geoip"));
    }

    [Fact]
    public async Task AnUnchangedDatabaseIsNotDownloadedAgain()
    {
        var files = new MemoryGeoFiles();
        var answers = new Answers(Database, "\"one\"") { Status = HttpStatusCode.NotModified };
        var downloader = new GeoDownloader(new HttpClient(answers), files);
        var source = Draft("geoip", "https://example.org/one.dat") with { Sha256 = "abc", ETag = "\"one\"", EntryCount = 3 };

        var download = await downloader.UpdateAsync(source, CancellationToken.None);

        Assert.False(download.Changed);
        Assert.Equal(3, download.EntryCount);
        Assert.False(files.Has("geoip"));
        Assert.Equal("\"one\"", answers.Asked);
    }

    [Fact]
    public async Task AnAddressThatAnswersWithSomethingElseIsRefused()
    {
        var files = new MemoryGeoFiles();
        var downloader = new GeoDownloader(new HttpClient(new Answers("<html>not a database</html>"u8.ToArray(), string.Empty)), files);

        await Assert.ThrowsAsync<InvalidDataException>(
            () => downloader.UpdateAsync(Draft("geoip", "https://example.org/one.dat"), CancellationToken.None));

        Assert.False(files.Has("geoip"));
    }

    [Fact]
    public async Task ARoundThatReplacesAFileSaysSo()
    {
        using var bench = new Bench();
        await OnlyAsync(bench, "geoip");
        var refresher = Refresher(bench, new Answers(Database, "\"one\""));

        var round = await refresher.RoundAsync(TimeSpan.FromHours(24), DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.True(round.Changed);
        Assert.Equal(1, round.Sources.Single(source => source.Name == "geoip").EntryCount);
    }

    [Fact]
    public async Task ARoundThatFindsTheSameFileOrNothingDueSaysNothingWasReplaced()
    {
        using var bench = new Bench();
        await OnlyAsync(bench, "geoip");
        var answers = new Answers(Database, "\"one\"");
        var refresher = Refresher(bench, answers);
        var now = DateTimeOffset.UtcNow;
        await refresher.RoundAsync(null, now, CancellationToken.None);
        answers.Status = HttpStatusCode.NotModified;

        var same = await refresher.RoundAsync(null, now, CancellationToken.None);
        var early = await refresher.RoundAsync(TimeSpan.FromHours(24), now.AddMinutes(30), CancellationToken.None);

        Assert.False(same.Changed);
        Assert.False(early.Changed);
        Assert.Equal(1, same.Sources.Single(source => source.Name == "geoip").EntryCount);
    }

    [Fact]
    public async Task ARoundWhoseDownloadFailsSaysNothingWasReplaced()
    {
        using var bench = new Bench();
        await OnlyAsync(bench, "geoip");
        var refresher = Refresher(bench, new Answers("<html>not a database</html>"u8.ToArray(), string.Empty));

        var round = await refresher.RoundAsync(null, DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.False(round.Changed);
        Assert.NotNull(round.Sources.Single(source => source.Name == "geoip").LastError);
    }

    private static GeoSource Draft(string name, string url) => new()
    {
        Name = name,
        Kind = GeoKind.Ip,
        Url = url,
    };

    // Leaves one source of the panel of a bench on, every source at an address of the examples.
    private static async Task OnlyAsync(Bench bench, string name)
    {
        foreach (var source in await bench.Db.GeoSources.ToListAsync())
        {
            source.IsEnabled = source.Name == name;
            source.Url = "https://example.org/" + source.Name + ".dat";
        }

        await bench.Db.SaveChangesAsync();
    }

    private static GeoRefresher Refresher(Bench bench, Answers answers) =>
        new(bench.Geo, new GeoDownloader(new HttpClient(answers), new MemoryGeoFiles()), NullLogger<GeoRefresher>.Instance);

    // Turns the fresh panel of a bench into one seeded by the first set: no source that joined later, no mark of the set.
    private static async Task SeededBeforeAsync(Bench bench, params string[] removed)
    {
        var later = GeoDefaults.Sources.Where(source => GeoDefaults.Since(source) > 1).Select(source => source.Name).ToArray();
        var gone = await bench.Db.GeoSources
            .Where(source => later.Contains(source.Name) || removed.Contains(source.Name))
            .ToListAsync();
        bench.Db.GeoSources.RemoveRange(gone);
        bench.Db.Seeds.RemoveRange(await bench.Db.Seeds.ToListAsync());
        await bench.Db.SaveChangesAsync();

        var position = 0;
        foreach (var source in await bench.Db.GeoSources.OrderBy(source => source.Position).ToListAsync())
        {
            source.Position = ++position;
        }

        await bench.Db.SaveChangesAsync();
    }

    private sealed class Answers : HttpMessageHandler
    {
        private readonly byte[] _body;

        private readonly string _etag;

        public Answers(byte[] body, string etag)
        {
            _body = body;
            _etag = etag;
        }

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string Asked { get; private set; } = string.Empty;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked = request.Headers.IfNoneMatch.ToString();
            var response = new HttpResponseMessage(Status) { Content = new ByteArrayContent(_body) };
            if (_etag.Length > 0)
            {
                response.Headers.ETag = EntityTagHeaderValue.Parse(_etag);
            }

            return Task.FromResult(response);
        }
    }
}
