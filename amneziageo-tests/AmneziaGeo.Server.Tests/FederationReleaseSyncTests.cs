using System.Security.Cryptography;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed class FederationReleaseSyncTests : IDisposable
{
    private const string Stable = "v2.0.10.0";
    private const string Older = "v2.0.9.0";
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("amneziageo-sync-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task ManualAndScheduledOperationsTransferOnlyTheNewestFileOnce()
    {
        var item = Installer();
        var catalogs = new[] { Source(Installer(Older)), Source(item), Source(item with { Sha256 = item.Sha256!.ToUpperInvariant() }) };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        var scheduled = SyncAsync(catalogs, Download, limit.Token);
        await started.Task.WaitAsync(limit.Token).ConfigureAwait(false);
        var manual = SyncAsync(catalogs, Download, limit.Token);
        Assert.Null(new ReleaseStore(_folder.FullName).Latest("stable"));
        resume.SetResult();

        var results = await Task.WhenAll(scheduled, manual).ConfigureAwait(false);
        Assert.Equal(1, results.Sum(result => result.Downloaded));
        Assert.Equal(1, results.Sum(result => result.Skipped));
        Assert.Equal(1, (await SyncAsync(catalogs, Download, limit.Token).ConfigureAwait(false)).Skipped);
        Assert.Equal(1, (await SyncAsync([catalogs[0]], Download, limit.Token).ConfigureAwait(false)).Skipped);
        Assert.Equal(1, requests);
        var store = new ReleaseStore(_folder.FullName);
        Assert.Equal(Stable, store.Latest("stable")?.Tag);
        Assert.Equal(Executable(), File.ReadAllBytes(store.ResolveIn(Stable, Name(item))!));

        async Task Download(Guid id, FederationCatalogItem offer, Stream body, CancellationToken ct)
        {
            Interlocked.Increment(ref requests);
            Assert.Equal(catalogs[1].ServerId, id);
            Assert.Equal(item.Id, offer.Id);
            await WriteAsync(id, offer, body, ct).ConfigureAwait(false);
            started.TrySetResult();
            await resume.Task.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task KeepsIndependentArchitecturesVariantsAndChannelNumbers()
    {
        var windows = Installer();
        var arm = Installer(arch: "arm64");
        var fdd = Installer(fdd: true);
        var beta = Installer(Stable + "-beta.10");
        var test = Installer(Older + "-test.2");

        var result = await SyncAsync([Source(windows, arm, fdd, beta, test), Source(Installer(Stable + "-beta.9"))]).ConfigureAwait(false);

        Assert.Equal(5, result.Downloaded);
        var store = new ReleaseStore(_folder.FullName);
        Assert.Equal(3, store.Read(Stable).Files.Count);
        Assert.Single(store.Read(Stable + "-beta.10").Files);
        Assert.Single(store.Read(Older + "-test.2").Files);
        Assert.Null(store.ResolveIn(Stable + "-beta.9", Name(beta)));
        Assert.Equal(3, store.List(1, 10).Total);
    }

    [Fact]
    public async Task AddsMissingFileToAnExistingReleaseWithoutReplacingTheOtherFiles()
    {
        var item = Installer();
        var next = Installer(arch: "arm64");
        await SyncAsync([Source(item)]).ConfigureAwait(false);
        var result = await SyncAsync([Source(item, next)]).ConfigureAwait(false);

        Assert.Equal(1, result.Downloaded);
        Assert.Equal(1, result.Skipped);
        var store = new ReleaseStore(_folder.FullName);
        Assert.Equal(2, store.Read(Stable).Files.Count);
        var manifest = ReleaseManifest.Parse(File.ReadAllText(store.ResolveIn(Stable, ReleaseManifest.FileName)!));
        Assert.Equal(2, manifest!.Installers.Count);
    }

    [Fact]
    public async Task ConflictingMirrorsOrLocalHashBlockTheReleaseWithoutTransferringAnything()
    {
        var item = Installer();
        var changed = item with { Sha256 = new string('a', 64) };
        var first = await SyncAsync([Source(item, Installer(fdd: true)), Source(changed)], Unexpected).ConfigureAwait(false);
        Assert.Equal(item.Id, Assert.Single(first.ConflictIds));
        Assert.Null(new ReleaseStore(_folder.FullName).Latest("stable"));

        await SyncAsync([Source(item)]).ConfigureAwait(false);
        var next = await SyncAsync([Source(changed)], Unexpected).ConfigureAwait(false);

        Assert.Equal(item.Id, Assert.Single(next.ConflictIds));
        Assert.Equal(item.Sha256, Assert.Single(new ReleaseStore(_folder.FullName).Read(Stable).Files).Sha256);
    }

    [Fact]
    public async Task RechecksTheCatalogBeforeStartingTheTransfer()
    {
        var calls = 0;
        var result = await FederationReleaseSync.RunAsync(new ReleaseStore(_folder.FullName),
            _ => Task.FromResult(new[] { Source(Installer(++calls == 1 ? Older : Stable)) }),
            Unexpected, NullLogger.Instance, CancellationToken.None).ConfigureAwait(false);

        Assert.Equal(1, result.Skipped);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DropsTheStagedReleaseIfPermissionIsLostOrANewerReleaseArrives(bool revoked)
    {
        var item = Installer(Older);
        var catalogs = new[] { Source(item) };
        var store = new ReleaseStore(_folder.FullName);
        var result = await FederationReleaseSync.RunAsync(store, _ => Task.FromResult(catalogs),
            async (peer, file, body, ct) =>
            {
                await WriteAsync(peer, file, body, ct).ConfigureAwait(false);
                if (revoked)
                {
                    catalogs = [];
                }
                else
                {
                    await store.CreateAsync(Stable[1..], "stable", null, ct).ConfigureAwait(false);
                    using var bytes = new MemoryStream(Executable());
                    await store.PutFileAsync(Stable, Name(Installer()), bytes, null, ct).ConfigureAwait(false);
                }
            }, NullLogger.Instance, CancellationToken.None).ConfigureAwait(false);

        Assert.Equal(1, result.Skipped);
        Assert.Null(store.ResolveIn(Older, Name(item)));
        Assert.Equal(revoked ? null : Stable, store.Latest("stable")?.Tag);
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("hash")]
    [InlineData("format")]
    public async Task AFailedFileNeverExposesAnIncompleteRelease(string fault)
    {
        await SyncAsync([Source(Installer(Older))]).ConfigureAwait(false);
        var arm = Installer(arch: "arm64");
        if (fault == "format")
        {
            arm = arm with { Sha256 = Installer().Sha256 };
        }

        var result = await SyncAsync([Source(Installer(), arm)], async (peer, file, body, ct) =>
        {
            if (file == arm)
            {
                await body.WriteAsync(fault == "truncated" ? new byte[3] : Executable(), ct).ConfigureAwait(false);
            }
            else
            {
                await WriteAsync(peer, file, body, ct).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);

        Assert.Equal(arm.Id, Assert.Single(result.FailedIds));
        Assert.Equal(0, result.Downloaded);
        var store = new ReleaseStore(_folder.FullName);
        Assert.Equal(Older, store.Latest("stable")?.Tag);
        Assert.Null(store.ResolveIn(Stable, Name(Installer())));
    }

    [Fact]
    public async Task UsesAnotherMatchingMirrorAfterAnInterruptedTransfer()
    {
        var item = Installer();
        var first = Source(item);
        var second = Source(item with { Sha256 = item.Sha256!.ToUpperInvariant() });
        var result = await SyncAsync([first, second, Source(Installer(Older))], async (peer, file, body, ct) =>
        {
            if (peer == first.ServerId)
            {
                await body.WriteAsync(new byte[5], ct).ConfigureAwait(false);
                throw new IOException("lost connection");
            }

            Assert.Equal(second.ServerId, peer);
            Assert.Equal(second.Items[0], file);
            Assert.Equal(0, body.Length);
            await WriteAsync(peer, file, body, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);

        Assert.Equal(1, result.Downloaded);
        Assert.Empty(result.FailedIds);
    }

    [Fact]
    public async Task RejectsTruncatedPackageMetadataWithoutAllocatingTheAdvertisedSize()
    {
        var bytes = new byte[68];
        "!<arch>\ncontrol.tar.gz  "u8.CopyTo(bytes);
        "9999999999"u8.CopyTo(bytes.AsSpan(56));
        var item = new FederationCatalogItem(Stable + ":amneziageo_2.0.10.0_amd64.deb",
            Version: Stable[1..], Channel: "stable", Platform: "linux", Architecture: "amd64",
            Sha256: Convert.ToHexStringLower(SHA256.HashData(bytes)), Bytes: bytes.Length);
        var result = await SyncAsync([Source(item)], (_, _, file, ct) =>
            file.WriteAsync(bytes, ct).AsTask()).ConfigureAwait(false);

        Assert.Equal(item.Id, Assert.Single(result.FailedIds));
        Assert.Null(new ReleaseStore(_folder.FullName).Latest("stable"));
    }

    [Fact]
    public async Task ANewerCatalogPreventsRetryingTheOldFileAtAnotherMirror()
    {
        var item = Installer(Older);
        var first = Source(item);
        var sources = new[] { first, Source(item) };
        var result = await FederationReleaseSync.RunAsync(new ReleaseStore(_folder.FullName), _ => Task.FromResult(sources),
            (peer, _, _, _) =>
            {
                Assert.Equal(first.ServerId, peer);
                sources = [Source(Installer()), .. sources];
                throw new IOException("lost connection");
            }, NullLogger.Instance, CancellationToken.None).ConfigureAwait(false);

        Assert.Equal(1, result.Skipped);
        Assert.Empty(result.FailedIds);
    }

    [Fact]
    public async Task InterruptedStagesRemainHiddenAndAreRemovedOnNextRun()
    {
        var root = Path.Combine(_folder.FullName, ReleaseStore.Folder);
        var stage = Directory.CreateDirectory(Path.Combine(root, ".federation-stage-" + Guid.NewGuid().ToString("N")));
        File.WriteAllBytes(Path.Combine(stage.FullName, Name(Installer())), [1, 2]);
        var store = new ReleaseStore(_folder.FullName);
        Assert.Null(store.Latest("stable"));
        using var stop = new CancellationTokenSource();
        var canceled = SyncAsync([Source(Installer())], async (peer, item, body, ct) =>
        {
            await WriteAsync(peer, item, body, ct).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
        }, stop.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled).ConfigureAwait(false);
        Assert.Empty(Directory.GetDirectories(root));
        Assert.Equal(1, (await SyncAsync([Source(Installer())]).ConfigureAwait(false)).Downloaded);
    }

    [Fact]
    public async Task ReportsPublishedFilesOnlyForTheirActualSources()
    {
        var item = Installer();
        var primary = Source(item);
        var duplicate = Source(item);
        var old = Source(Installer(Older));
        var empty = Source();
        var reports = new Dictionary<Guid, FederationReleaseResult>();
        var total = await SyncAsync([old, primary, duplicate, empty], report: reports.Add).ConfigureAwait(false);

        Assert.Equal(1, total.Downloaded);
        Assert.Equal(0, total.Skipped);
        Assert.Equal(4, reports.Count);
        Assert.Equal(1, reports[primary.ServerId].Downloaded);
        Assert.Equal(1, reports[duplicate.ServerId].Skipped);
        Assert.Equal(1, reports[old.ServerId].Skipped);
        Assert.Equal(0, reports[empty.ServerId].Skipped);
        Assert.All(reports.Values, report => Assert.Null(report.Error));

        reports.Clear();
        var again = await SyncAsync([old, primary, duplicate], Unexpected, report: reports.Add).ConfigureAwait(false);
        Assert.Equal(1, again.Skipped);
        Assert.All(reports.Values, report => Assert.Equal(1, report.Skipped));
    }

    [Fact]
    public async Task ReportsEachFailedMirrorEvenWhenTheNextOneWorks()
    {
        var item = Installer();
        var first = Source(item);
        var second = Source(item);
        var third = Source(item);
        var reports = new Dictionary<Guid, FederationReleaseResult>();
        var total = await SyncAsync([first, second, third], DownloadAsync, report: reports.Add).ConfigureAwait(false);

        Assert.Equal(1, total.Downloaded);
        Assert.Equal(0, total.Failed);
        Assert.Null(total.Error);
        var denied = reports[first.ServerId];
        Assert.Equal(1, denied.Failed);
        Assert.Equal(0, denied.Skipped);
        Assert.Equal("http-401", denied.Error);
        var failed = Assert.Single(denied.FailedIds);
        Assert.Equal(item.Id, failed);
        Assert.Equal("timeout", reports[second.ServerId].Error);
        Assert.Equal(1, reports[third.ServerId].Downloaded);
        Assert.Null(reports[third.ServerId].Error);

        Task DownloadAsync(
            Guid peer,
            FederationCatalogItem offer,
            Stream body,
            CancellationToken ct)
        {
            if (peer == first.ServerId)
            {
                throw new HttpRequestException("private diagnostic", null, System.Net.HttpStatusCode.Unauthorized);
            }

            if (peer == second.ServerId)
            {
                throw new OperationCanceledException("source timed out");
            }

            return WriteAsync(peer, offer, body, ct);
        }
    }

    [Fact]
    public async Task ReportsOnlyConflictingSourcesAndSkipsOlderVersions()
    {
        var item = Installer();
        var primary = Source(item);
        var digest = new string('b', 64);
        var conflicting = Source(item with { Sha256 = digest });
        var older = Source(Installer(Older));
        var reports = new Dictionary<Guid, FederationReleaseResult>();
        var total = await SyncAsync([primary, conflicting, older], Unexpected, report: reports.Add).ConfigureAwait(false);

        Assert.Equal(1, total.Conflicts);
        Assert.Equal("conflict", reports[primary.ServerId].Error);
        Assert.Equal("conflict", reports[conflicting.ServerId].Error);
        Assert.Equal(1, reports[primary.ServerId].Conflicts);
        Assert.Equal(1, reports[conflicting.ServerId].Conflicts);
        Assert.Null(reports[older.ServerId].Error);
        Assert.Equal(1, reports[older.ServerId].Skipped);
    }

    [Fact]
    public async Task DoesNotCountDiscardedStagesAsDownloaded()
    {
        var x64 = Source(Installer());
        var arm = Source(Installer(arch: "arm64"));
        var reports = new Dictionary<Guid, FederationReleaseResult>();
        var total = await SyncAsync([x64, arm], DownloadAsync, report: reports.Add).ConfigureAwait(false);

        Assert.Equal(1, total.Failed);
        Assert.Equal(0, total.Downloaded);
        Assert.Equal(0, reports[x64.ServerId].Downloaded);
        Assert.Equal(1, reports[x64.ServerId].Skipped);
        Assert.Null(reports[x64.ServerId].Error);
        Assert.Equal(1, reports[arm.ServerId].Failed);
        Assert.Equal("invalid", reports[arm.ServerId].Error);

        Task DownloadAsync(
            Guid peer,
            FederationCatalogItem offer,
            Stream body,
            CancellationToken ct)
        {
            if (peer == arm.ServerId)
            {
                throw new InvalidDataException("rejected file");
            }

            return WriteAsync(peer, offer, body, ct);
        }
    }

    private Task<FederationReleaseResult> SyncAsync(
        FederationReleaseSource[] sources,
        Func<Guid, FederationCatalogItem, Stream, CancellationToken, Task>? download = null,
        CancellationToken ct = default,
        Action<Guid, FederationReleaseResult>? report = null)
    {
        var store = new ReleaseStore(_folder.FullName);
        var transfer = download ?? WriteAsync;
        return FederationReleaseSync.RunAsync(store, _ => Task.FromResult(sources), transfer, NullLogger.Instance, ct, report);
    }

    private static Task Unexpected(Guid id, FederationCatalogItem file, Stream output, CancellationToken ct) =>
        throw new InvalidOperationException("unexpected download: " + file.Id);

    private static Task WriteAsync(Guid id, FederationCatalogItem item, Stream file, CancellationToken ct) =>
        file.WriteAsync(Executable(item.Architecture!), ct).AsTask();

    private static FederationCatalogItem Installer(string tag = Stable, string arch = "x64", bool fdd = false)
    {
        var version = tag[1..].Split('-')[0];
        var name = $"AmneziaGeo-{version}-win-{arch}{(fdd ? "-fdd" : "")}.exe";
        var channel = tag.Split('-').Skip(1).FirstOrDefault()?.Split('.')[0] ?? "stable";
        var bytes = Executable(arch);
        return new FederationCatalogItem(tag + ":" + name, Version: version, Channel: channel, Platform: "windows",
            Architecture: arch, Sha256: Convert.ToHexStringLower(SHA256.HashData(bytes)), Bytes: bytes.Length);
    }

    private static FederationReleaseSource Source(params FederationCatalogItem[] items) => new(Guid.NewGuid(), items);

    private static string Name(FederationCatalogItem item) => item.Id.Split(':')[1];

    private static byte[] Executable(string arch = "x64")
    {
        var bytes = new byte[128];
        "MZ"u8.CopyTo(bytes);
        bytes[60] = 64;
        "PE"u8.CopyTo(bytes.AsSpan(64));
        bytes[68] = 0x64;
        bytes[69] = arch == "x64" ? (byte)0x86 : (byte)0xaa;
        return bytes;
    }
}
