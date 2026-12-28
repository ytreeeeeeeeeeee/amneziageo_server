using System.Security.Cryptography;
using System.Text.Json;
using AmneziaGeo.Server.Api.ClientUpdates;
using AmneziaGeo.Server.Api.Components;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Api.Updates;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Updates;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed class FederationCatalogTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("amneziageo-federation-catalog-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [InlineData("docker", "stopped")]
    [InlineData("package", "running")]
    public void OffersInstalledProxyForPairingRegardlessOfProcessState(string kind, string state)
    {
        var catalog = ComponentCatalog.Empty with { Proxy = new ComponentStatus(true, kind, state, false) };

        Assert.Equal("proxy", Assert.Single(FederationAvailability.Roles(catalog)));
        Assert.Empty(FederationAvailability.Roles(ComponentCatalog.Empty));
    }

    [Fact]
    public void AcceptsOnlyTheFieldsAllowedForEachRole()
    {
        var vpn = new FederationCatalog("amnezia", true, [new FederationCatalogItem("42", "vpn.example.net", 443)]);
        var subscriptions = new FederationCatalog("subscriptions", true, [new FederationCatalogItem("service", Port: 2096)]);
        var proxy = new FederationCatalog("proxy", true, [new FederationCatalogItem("42", "vpn.example.net", 443,
            Transport: "websocket", RequiresAuth: true)]);
        var installer = new FederationCatalogItem("v2.0.2.0:AmneziaGeo-2.0.2.0-win-x64.exe",
            Version: "2.0.2.0", Channel: "stable", Platform: "windows", Architecture: "x64", Sha256: new string('b', 64), Bytes: 5);
        var updates = new FederationCatalog("updates", true, [installer]);

        Assert.True(FederationCatalogs.Valid([vpn, subscriptions, updates, proxy]));
        Assert.False(FederationCatalogs.Valid([proxy with { Items = [new FederationCatalogItem("publication-secret")] }]));
        Assert.False(FederationCatalogs.Valid([proxy with { Items = [proxy.Items[0] with { Transport = "invalid" }] }]));
        Assert.False(FederationCatalogs.Valid([vpn, vpn]));
        Assert.False(FederationCatalogs.Valid([vpn with { Available = false }]));
        Assert.False(FederationCatalogs.Valid([vpn with { Items = [vpn.Items[0] with { Address = "vpn.example.net/secret", Port = 0 }] }]));
        Assert.False(FederationCatalogs.Valid([vpn with { Items = [null!] }]));
        Assert.False(FederationCatalogs.Valid([vpn with { Items = Enumerable.Repeat(vpn.Items[0], FederationCatalogs.MaxItems + 1).ToArray() }]));
        Assert.False(FederationCatalogs.Valid([subscriptions with { Items = [new FederationCatalogItem("client-subscription-secret")] }]));
        Assert.False(FederationCatalogs.Valid([subscriptions with { Items = [subscriptions.Items[0] with { Address = "vpn.example.net" }] }]));
        Assert.False(FederationCatalogs.Valid([updates with { Items = [installer with { Channel = "beta" }] }]));
        Assert.False(FederationCatalogs.Valid([updates with { Items = [installer with { Architecture = "arm64" }] }]));
        Assert.False(FederationCatalogs.Valid([updates with { Items = [installer with { Sha256 = "truncated" }] }]));
        Assert.False(FederationCatalogs.Valid([null!]));
    }

    [Fact]
    public void RejectsUnknownCatalogAndItemProperties()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FederationCatalog>(
            """{"role":"subscriptions","available":true,"items":[],"extra":"unexpected"}""", FederationProtocol.Json));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FederationCatalog>(
            """{"role":"subscriptions","available":true,"items":[{"id":"service","token":"unexpected"}]}""", FederationProtocol.Json));
    }

    [Fact]
    public async Task ExportsOnlyReadyDirectEndpointsAndSubscriptionServiceMetadata()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync().ConfigureAwait(false);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options);
        await db.Database.MigrateAsync().ConfigureAwait(false);
        var ready = new ConfigEntity
        {
            Name = "internal-interface-name",
            Host = "fd12:3456::1",
            ListenPort = 443,
            PrivateKey = "fixture-vpn-key",
            PresharedKey = "fixture-psk",
            WebSocketPath = "fixture-private-path",
        };
        db.TransportProxies.AddRange(
            new TransportProxyEntity { Name = "local", Host = "local.example.net", Port = 443, Secret = "fixture-secret", Path = "fixture-path" },
            new TransportProxyEntity { Name = "external", Host = "remote.example.net", Port = 444, Hosted = false },
            new TransportProxyEntity { Name = "off", Host = "off.example.net", Port = 445, IsEnabled = false });
        db.Configs.AddRange(
            ready,
            new ConfigEntity { Name = "udp-private", Host = "vpn.example.net", ListenPort = 444, UdpPrivate = true },
            new ConfigEntity { Name = "inactive", Host = "vpn.example.net", ListenPort = 445, IsEnabled = false },
            new ConfigEntity { Name = "link-down", Host = "vpn.example.net", ListenPort = 446 });
        await db.SaveChangesAsync().ConfigureAwait(false);
        var network = new Ledger();
        network.Links.UnionWith([ready.Name, "udp-private", "inactive", "link-down"]);
        network.Down.Add("link-down");
        using var services = new ServiceCollection().BuildServiceProvider();
        var updates = new ClientUpdateState();
        var local = new LocalComponents(services.GetRequiredService<IServiceScopeFactory>(),
            new PanelHealth(string.Empty, Path.Combine(_folder.FullName, "health")), updates, NullLogger<LocalComponents>.Instance);
        var subscriptions = new SubscriptionState
        {
            Current = new SubscriptionSettings { IsEnabled = true, Separate = true, Port = 2096, Path = "fixture-subscription-path" },
        };
        var runtime = new EndpointRuntime();
        var source = new FederationCatalogs(db, runtime, network, updates, subscriptions,
            new ComponentRuntime(new UpdateOptions(), local), NullLogger<FederationCatalogs>.Instance);

        var catalog = await source.ReadAsync(["subscriptions", "amnezia", "proxy"], CancellationToken.None).ConfigureAwait(false);

        Assert.Collection(catalog,
            item =>
            {
                Assert.Equal("amnezia", item.Role);
                Assert.True(item.Available);
                Assert.Equal(new FederationCatalogItem("1", ready.Host, 443), Assert.Single(item.Items));
            },
            item =>
            {
                Assert.Equal("proxy", item.Role);
                Assert.True(item.Available);
                var proxy = Assert.Single(item.Items);
                Assert.Equal("local.example.net", proxy.Address);
                Assert.True(proxy.RequiresAuth);
            },
            item =>
            {
                Assert.Equal("subscriptions", item.Role);
                Assert.True(item.Available);
                Assert.Equal(new FederationCatalogItem("service", Port: 2096), Assert.Single(item.Items));
            });
        Assert.True(FederationCatalogs.Valid(catalog));
        var json = JsonSerializer.Serialize(catalog, FederationProtocol.Json);
        Assert.DoesNotContain("fixture-", json, StringComparison.Ordinal);
        Assert.DoesNotContain(ready.Name, json, StringComparison.Ordinal);

        local.Set(local.Roles with { Proxy = false });
        var removed = Assert.Single(await source.ReadAsync(["proxy"], CancellationToken.None).ConfigureAwait(false));
        Assert.DoesNotContain(removed.Items, item => item.Address == "local.example.net");

        runtime.Begin(false);
        var stopped = await source.ReadAsync(["amnezia"], CancellationToken.None).ConfigureAwait(false);

        var vpn = Assert.Single(stopped);
        Assert.False(vpn.Available);
        Assert.Empty(vpn.Items);
    }

    [Fact]
    public void OffersAvailableInstallersByChannelAndPlatformWithoutReleaseDescription()
    {
        var store = new ReleaseStore(_folder.FullName);
        var stable = new ReleaseTag(new Version(2, 0, 2, 0), ReleaseChannel.Stable, 0);
        var beta = new ReleaseTag(new Version(2, 0, 2, 1), ReleaseChannel.Beta, 1);
        var test = new ReleaseTag(new Version(2, 0, 2, 2), ReleaseChannel.Test, 1);
        var old = new ReleaseTag(new Version(2, 0, 1, 0), ReleaseChannel.Stable, 0);
        Write(stable, present: true, exactLength: true);
        Write(beta, present: true, exactLength: true);
        Write(test, present: true, exactLength: false);
        Write(old, present: true, exactLength: true);
        Write(new ReleaseTag(new Version(2, 0, 3, 0), ReleaseChannel.Stable, 0), present: false, exactLength: true);

        var items = FederationUpdateCatalog.ReadReleases(store, CancellationToken.None);

        Assert.Collection(items,
            item => Assert.Equal("v2.0.2.0:AmneziaGeo-2.0.2.0-win-x64.exe", item.Id),
            item => Assert.Equal("v2.0.2.1-beta.1:AmneziaGeo-2.0.2.1-win-x64.exe", item.Id));
        Assert.True(FederationCatalogs.Valid([new FederationCatalog("updates", true, items)]));
        Assert.DoesNotContain("private release notes", JsonSerializer.Serialize(items, FederationProtocol.Json), StringComparison.Ordinal);

        void Write(ReleaseTag tag, bool present, bool exactLength)
        {
            var directory = Directory.CreateDirectory(Path.Combine(_folder.FullName, ReleaseStore.Folder, tag.ToString()));
            var file = $"AmneziaGeo-{tag.Version}-win-x64.exe";
            var bytes = new byte[] { 1, 2, 3, 4 };
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var artifact = new ReleaseFileInfo(file, exactLength ? bytes.Length : bytes.Length + 1, sha256, string.Empty);
            if (present)
            {
                File.WriteAllBytes(Path.Combine(directory.FullName, file), bytes);
            }

            var manifest = ReleaseManifest.Build(tag, "private release notes", [artifact]);
            File.WriteAllText(Path.Combine(directory.FullName, ReleaseManifest.FileName), manifest.Serialize());
        }
    }

    [Fact]
    public void OffersDistinctInstallerVariantsWithinTheExistingCatalogLimit()
    {
        var store = new ReleaseStore(_folder.FullName);
        var version = new Version(2, 0, 3, 0);
        var releases = ReleaseChannel.All.Select(channel => new ReleaseTag(version, channel, channel == ReleaseChannel.Stable ? 0 : 1)).ToArray();
        var installers = ReleaseSlots.Of(version, includeLegacy: true).Where(slot => !slot.IsPatch).ToArray();
        var bytes = new byte[] { 1, 2, 3, 4 };
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var files = installers.Select(slot => new ReleaseFileInfo(slot.Name, bytes.Length, sha256, string.Empty)).ToArray();
        foreach (var tag in releases)
        {
            var directory = Directory.CreateDirectory(Path.Combine(_folder.FullName, ReleaseStore.Folder, tag.ToString()));
            foreach (var file in files)
            {
                File.WriteAllBytes(Path.Combine(directory.FullName, file.Name), bytes);
            }

            var manifest = ReleaseManifest.Build(tag, string.Empty, files);
            File.WriteAllText(Path.Combine(directory.FullName, ReleaseManifest.FileName), manifest.Serialize());
        }

        var local = FederationUpdateCatalog.ReadReleases(store, CancellationToken.None, forExchange: false);
        var catalog = FederationUpdateCatalog.ReadReleases(store, CancellationToken.None);

        Assert.Equal(installers.Length * releases.Length, local.Length);
        Assert.Equal(FederationCatalogContract.MaxItems, catalog.Length);
        Assert.True(FederationCatalogContract.Valid([new FederationCatalog("updates", true, catalog)]));
        foreach (var channel in ReleaseChannel.All)
        {
            Assert.Equal(8, catalog.Count(item => item.Channel == channel));
            Assert.Contains(catalog, item => item.Channel == channel && item.Platform == "android" && item.Architecture == "arm64");
        }

        Directory.Delete(Path.Combine(_folder.FullName, ReleaseStore.Folder, releases.Single(tag => tag.Channel == ReleaseChannel.Test).ToString()), true);
        catalog = FederationUpdateCatalog.ReadReleases(store, CancellationToken.None);
        Assert.Equal(2 * installers.Length, catalog.Length);
        Assert.All(catalog.Where(item => item.Platform == "windows" && item.Architecture == "x64").GroupBy(item => item.Channel),
            group => Assert.Equal(2, group.Count()));
    }

    [Fact]
    public void ComparesOnlyMatchingChannelsAndInstallerSlots()
    {
        var local = new[]
        {
            Installer("v2.0.10.0", "win-x64.exe"),
            Installer("v2.0.2.0", "win-x64-fdd.exe"),
            Installer("v2.0.11.0", "win-arm64.exe"),
            Installer("v2.0.3.8-beta.9", "win-x64.exe"),
            Installer("v2.0.3.8-test.12", "win-x64.exe"),
        };
        var remote = new[]
        {
            Installer("v2.0.9.0", "win-x64.exe"),
            Installer("v2.0.2.0", "win-x64-fdd.exe", sha: 'b'),
            Installer("v2.0.11.0", "win-arm64.exe", bytes: 6),
            Installer("v2.0.3.8-beta.10", "win-x64.exe"),
            Installer("v2.0.3.8-test.12", "win-x64.exe", sha: 'A'),
            Installer("v2.0.3.0", "win-arm64-fdd.exe"),
            Installer("v3.0.0.0", "android-arm64.apk"),
        };

        var comparison = FederationUpdateCatalog.Compare(local, remote);

        Assert.Collection(comparison,
            item => Assert.Equal(("older", "v2.0.10.0"), (item.Status, item.LocalTag)),
            item => Assert.Equal(("conflict", "fdd"), (item.Status, item.Variant)),
            item => Assert.Equal(("conflict", "arm64"), (item.Status, item.Architecture)),
            item => Assert.Equal(("newer", "v2.0.3.8-beta.9", "v2.0.3.8-beta.10"), (item.Status, item.LocalTag, item.RemoteTag)),
            item => Assert.Equal(("same", "test"), (item.Status, item.Channel)),
            item => Assert.Equal(("missing", null, "fdd"), (item.Status, item.LocalTag, item.Variant)),
            item => Assert.Equal(("missing", null, "android"), (item.Status, item.LocalTag, item.Platform)));

        static FederationCatalogItem Installer(string tag, string suffix, char sha = 'a', long bytes = 5)
        {
            Assert.True(ReleaseTag.TryParse(tag, out var release));
            var artifact = ReleaseSlots.Find(release.Version, $"AmneziaGeo-{release.Version}-{suffix}")!;
            return new FederationCatalogItem(tag + ":" + artifact.Name, Version: release.Version.ToString(), Channel: release.Channel,
                Platform: artifact.Platform, Architecture: artifact.Arch, Sha256: new string(sha, 64), Bytes: bytes);
        }
    }
}
