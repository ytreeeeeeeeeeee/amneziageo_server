using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Routing.Host;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using AmneziaGeo.Server.Api.ClientUpdates;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Firewall;
using AmneziaGeo.Server.Updates;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace AmneziaGeo.Server.Tests;

public sealed class ClientUpdateTests : IDisposable
{
    private static readonly PanelSettings Panel = PanelDefaults.Settings with { Path = "panel" };

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("amneziageo-client-updates-");

    public void Dispose()
    {
        Pools.ClearUnder(_folder.FullName);
        _folder.Delete(recursive: true);
    }

    [Fact]
    public void TheReleasesStartOffFromAStoreOfThePanel()
    {
        var settings = ClientUpdateDefaults.Settings;

        Assert.False(settings.IsEnabled);
        Assert.True(settings.Own);
        Assert.True(settings.Default);
        Assert.Equal(PanelDefaults.Port, settings.PortOr(PanelDefaults.Port));
        Assert.Equal("/", settings.Prefix);
        Assert.Null(ClientUpdateRules.Check(settings with { Path = "u7f3" }, Panel));
    }

    [Theory]
    [InlineData("api", 0, "updates-path-taken")]
    [InlineData("panel", 0, "updates-path-taken")]
    [InlineData("sub/x", 0, "updates-path-taken")]
    [InlineData("api", 9443, null)]
    [InlineData("", 0, "bad-updates-path")]
    [InlineData("../x", 0, "bad-updates-path")]
    [InlineData("up dates", 0, "bad-updates-path")]
    [InlineData("updates", 70000, "bad-port")]
    public void APathOfTheStoreMayNotMeetThePanelOnItsPort(string path, int port, string? code)
    {
        var settings = ClientUpdateDefaults.Settings with { IsEnabled = true, Path = path, Port = port };

        Assert.Equal(code, ClientUpdateRules.Check(settings, Panel)?.Code);
    }

    [Fact]
    public void TheDirectoryIsAFullPathOrNothing()
    {
        var settings = ClientUpdateDefaults.Settings with { IsEnabled = true, Path = "updates" };

        Assert.Null(ClientUpdateRules.Check(settings with { Directory = Path.GetTempPath() }, Panel));
        Assert.Equal("bad-updates-directory", ClientUpdateRules.Check(settings with { Directory = "releases" }, Panel)?.Code);
        Assert.Equal("bad-updates-directory", ClientUpdateRules.Check(settings with { Directory = Path.Combine(Path.GetTempPath(), "..", "x") }, Panel)?.Code);
    }

    [Theory]
    [InlineData("https://updates.example.net/", "secret", null)]
    [InlineData("https://updates.example.net/u/", "secret", null)]
    [InlineData("http://10.0.0.5:8444", "secret", null)]
    [InlineData("updates.example.net", "secret", "bad-updates-address")]
    [InlineData("ftp://updates.example.net", "secret", "bad-updates-address")]
    [InlineData("https://updates.example.net/?x=1", "secret", "bad-updates-address")]
    [InlineData("", "secret", "bad-updates-address")]
    [InlineData("https://updates.example.net/", "se cret", "bad-updates-token")]
    public void AnAddressIsAWebAddressWithoutAQuery(string address, string token, string? code)
    {
        var settings = ClientUpdateDefaults.Settings with { IsEnabled = true, Source = ClientUpdateDefaults.Address, Address = address, Token = token };

        Assert.Equal(code, ClientUpdateRules.Check(settings, Panel)?.Code);
        Assert.Equal("bad-updates-source", ClientUpdateRules.Check(settings with { Source = "github" }, Panel)?.Code);
    }

    [Fact]
    public void OnlyWhatMovesTheStoreBindsItAnew()
    {
        var settings = ClientUpdateDefaults.Settings with { IsEnabled = true, Path = "updates", Token = "t" };

        Assert.False(settings.Rebinds(settings with { Default = false }));
        Assert.False(settings.Rebinds(settings with { Path = "/updates/" }));
        Assert.True(settings.Rebinds(settings with { Path = "other" }));
        Assert.True(settings.Rebinds(settings with { Port = 8444 }));
        Assert.True(settings.Rebinds(settings with { Directory = "/srv/updates" }));
        Assert.True(settings.Rebinds(settings with { Token = "u" }));
        Assert.True(settings.Rebinds(settings with { IsEnabled = false }));
        Assert.True(settings.Rebinds(settings with { Source = ClientUpdateDefaults.Address, Address = "https://u.example.net" }));
    }

    [Fact]
    public async Task TheSettingsAreKeptInTheDatabase()
    {
        var database = Path.Combine(_folder.FullName, "server.db");
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={database}").Options);
        await using (db)
        {
            await db.Database.MigrateAsync();
            var store = new ClientUpdateStore(db);

            var before = await store.ReadAsync(CancellationToken.None);
            var saved = await store.SaveAsync(
                new ClientUpdateSettings
                {
                    IsEnabled = true,
                    Source = ClientUpdateDefaults.Address,
                    Address = "https://updates.example.net/u",
                    Token = "secret",
                    Directory = "/srv/updates",
                    Port = 8444,
                    Path = "u7f3",
                    Default = false,
                },
                CancellationToken.None);
            var again = await store.ReadAsync(CancellationToken.None);

            Assert.Equal(ClientUpdateDefaults.Settings, before);
            Assert.Equal(saved, again);
            Assert.True(again.IsEnabled);
            Assert.False(again.Own);
            Assert.Equal("https://updates.example.net/u", again.Address);
            Assert.Equal("secret", again.Token);
            Assert.Equal("/srv/updates", again.Directory);
            Assert.Equal(8444, again.Port);
            Assert.Equal("u7f3", again.Path);
            Assert.False(again.Default);
        }
    }

    [Fact]
    public void TheHealthOfTheReleasesFollowsTheirSource()
    {
        var now = DateTimeOffset.Parse("2026-10-25T12:00:00Z", null);
        var facts = new ServiceFacts(
            [],
            PanelDefaults.Port,
            SubscriptionDefaults.Settings with { IsEnabled = false },
            string.Empty,
            new Dictionary<int, string>(),
            new Dictionary<string, FrontFacts>(),
            true,
            new HashSet<string>(StringComparer.Ordinal),
            new Dictionary<ServicePort, string> { [new ServicePort(FirewallPlan.Tcp, 8444)] = PortState.Closed },
            new ResolverFacts(false, false, 0, string.Empty),
            []);

        var off = ServiceChecks.Of(facts, now);
        var shared = ServiceChecks.Of(facts with { Updates = new ClientUpdateFacts(true, true, PanelDefaults.Port, true, string.Empty, string.Empty) }, now).Single();
        var apart = ServiceChecks.Of(facts with { Updates = new ClientUpdateFacts(true, true, 8444, false, string.Empty, string.Empty) }, now).Single();
        var refused = ServiceChecks.Of(facts with { Updates = new ClientUpdateFacts(true, true, 8445, false, "updates-port-busy", string.Empty) }, now).Single();
        var unwritable = ServiceChecks.Of(facts with { Updates = new ClientUpdateFacts(true, true, PanelDefaults.Port, true, "updates-directory", string.Empty) }, now).Single();
        var remote = ServiceChecks.Of(facts with { Updates = new ClientUpdateFacts(true, false, 0, false, string.Empty, "the service did not answer") }, now).Single();
        var ports = ServiceChecks.Exposed([], SubscriptionDefaults.Settings, new ClientUpdateFacts(true, true, 8444, false, string.Empty, string.Empty));

        Assert.Empty(off);
        Assert.Equal(ServiceChecks.Updates, shared.Kind);
        Assert.True(shared.Shared);
        Assert.True(shared.Works);
        Assert.Empty(shared.Ports);
        Assert.Equal([new ServicePort(FirewallPlan.Tcp, 8444)], apart.Ports);
        Assert.Equal(ServiceChecks.PortClosed, apart.Faults.Single().Code);
        Assert.Equal(ServiceChecks.PortRefused, refused.Faults.Single().Code);
        Assert.Equal(ServiceChecks.UpdatesDirectory, unwritable.Faults.Single().Code);
        Assert.Equal(ServiceChecks.UpdatesAddress, remote.Faults.Single().Code);
        Assert.Equal("the service did not answer", remote.Faults.Single().Detail);
        Assert.Equal("client updates", ServiceChecks.Label(remote));
        Assert.Equal([new ServicePort(FirewallPlan.Tcp, 8444)], ports);
    }

    [Fact]
    public void TheClientsReadTheReleasesAtTheHostTheyAsked()
    {
        var own = ClientUpdateDefaults.Settings with { IsEnabled = true, Path = "u7f3" };
        var apart = own with { Port = 8444 };
        var remote = own with { Source = ClientUpdateDefaults.Address, Address = "https://updates.example.net/u" };

        Assert.Equal("https://vpn.example.net:8443/u7f3/", ClientUpdateAnswers.Url(own, PanelDefaults.Settings, "vpn.example.net"));
        Assert.Equal("https://[2001:db8::1]:8444/u7f3/", ClientUpdateAnswers.Url(apart, PanelDefaults.Settings, "2001:db8::1"));
        Assert.Equal("https://updates.example.net/u/", ClientUpdateAnswers.Url(remote, PanelDefaults.Settings, "vpn.example.net"));
        Assert.Equal(string.Empty, ClientUpdateAnswers.Url(own with { IsEnabled = false }, PanelDefaults.Settings, "vpn.example.net"));
    }

    [Fact]
    public void ADraftKeepsTheTokenItIsNotGiven()
    {
        var held = ClientUpdateDefaults.Settings with { Token = "kept", Path = "u7f3" };

        var draft = ClientUpdateAnswers.Draft(new ClientUpdateRequest(true, null, null, null, " /srv/updates ", null, " /u7f3/ ", null), held);
        var replaced = ClientUpdateAnswers.Draft(new ClientUpdateRequest(true, "address", " https://u.example.net ", " new ", null, 8444, null, false), held);

        Assert.True(draft.IsEnabled);
        Assert.True(draft.Own);
        Assert.Equal("kept", draft.Token);
        Assert.Equal("/srv/updates", draft.Directory);
        Assert.Equal("u7f3", draft.Path);
        Assert.Equal(0, draft.Port);
        Assert.True(draft.Default);
        Assert.False(replaced.Own);
        Assert.Equal("https://u.example.net", replaced.Address);
        Assert.Equal("new", replaced.Token);
        Assert.Equal(8444, replaced.Port);
        Assert.False(replaced.Default);
    }

    [Theory]
    [InlineData("address", "https://updates.example.org/feed/", "kept")]
    [InlineData("address", "https://other.example.org/feed", "")]
    [InlineData("address", "https://updates.example.org/other", "")]
    [InlineData("address", "https://updates.example.org:8445/feed", "")]
    [InlineData("own", "", "")]
    public void AManagementTokenBelongsToOneService(string source, string address, string expected)
    {
        var held = ClientUpdateDefaults.Settings with
        {
            Source = ClientUpdateDefaults.Address,
            Address = "https://updates.example.org/feed",
            Token = "kept",
        };
        var request = new ClientUpdateRequest(true, source, address, null, null, null, null, null);
        var draft = ClientUpdateAnswers.Draft(request, held);
        Assert.Equal(expected, draft.Token);
    }

    [Fact]
    public async Task TheHelloNamesTheReleasesWhileTheyAreServed()
    {
        var state = new ClientUpdateState();
        var offer = new UpdatesOffer(state, PanelDefaults.Settings);
        var peer = Peer("vpn.example.net");
        var own = ClientUpdateDefaults.Settings with { IsEnabled = true, Path = "u7f3" };
        var pin = new string('a', 64);

        var off = await offer.OfferAsync(peer, CancellationToken.None);
        state.Current = own;
        var unserved = await offer.OfferAsync(peer, CancellationToken.None);
        state.Store = new ReleaseStore(_folder.FullName, TimeProvider.System);
        var served = await offer.OfferAsync(peer, CancellationToken.None);
        state.Current = own with { LinkedOnly = true };
        var hidden = await offer.OfferAsync(peer, CancellationToken.None).ConfigureAwait(false);
        Assert.Null(hidden);
        state.Current = own with { Source = ClientUpdateDefaults.Address, Address = "https://updates.example.net/u", Default = false };
        state.Pin = pin;
        var apart = await offer.OfferAsync(peer, CancellationToken.None);

        Assert.Equal(FeatureNames.Updates, offer.Name);
        Assert.Null(off);
        Assert.Null(unserved);
        var local = Assert.IsType<UpdatesFeature>(served);
        Assert.Equal(new UpdateSourceFeature("https://vpn.example.net:8443/u7f3/", true, string.Empty), Assert.Single(local.Sources));
        Assert.Equal(local.Sources[0].Url, local.Url);
        Assert.True(local.Default);
        Assert.Empty(local.Pin);
        var external = Assert.IsType<UpdatesFeature>(apart);
        Assert.Equal(new UpdateSourceFeature("https://updates.example.net/u/", false, pin), Assert.Single(external.Sources));
        Assert.Equal(external.Sources[0].Url, external.Url);
        Assert.False(external.Default);
        Assert.Equal(pin, external.Pin);
    }

    [Fact]
    public async Task HelloOffersDistinctUpdateSourcesInConfiguredOrder()
    {
        var pin = new string('b', 64);
        var state = new ClientUpdateState
        {
            Current = ClientUpdateDefaults.Settings with
            {
                IsEnabled = true, Source = ClientUpdateDefaults.Address, Address = "https://updates.example.net/u",
                AdditionalSources = [
                    new("https://updates.example.net/u/", pin),
                    new("https://backup.example.net/releases", pin),
                    new("https://archive.example.net/", string.Empty),
                ],
            },
        };
        var offer = new UpdatesOffer(state, PanelDefaults.Settings);
        var result = Assert.IsType<UpdatesFeature>(await offer.OfferAsync(Peer("vpn.example.net"), CancellationToken.None));
        Assert.Equal("https://updates.example.net/u/", result.Url);
        Assert.Equal([
            new UpdateSourceFeature("https://updates.example.net/u/", true, string.Empty),
            new UpdateSourceFeature("https://backup.example.net/releases/", false, pin),
            new UpdateSourceFeature("https://archive.example.net/", false, string.Empty),
        ], result.Sources);
    }

    [Theory]
    [InlineData("http://updates.example.net/", "")]
    [InlineData("https://user:pass@updates.example.net/", "")]
    [InlineData("https://updates.example.net/?token=value", "")]
    [InlineData("https://updates.example.net/", "invalid")]
    public void AdditionalUpdateSourcesRequireHttpsAndAValidOptionalPin(string url, string pin)
    {
        var settings = ClientUpdateDefaults.Settings with { Path = "u7f3", AdditionalSources = [new(url, pin)] };
        Assert.Equal("bad-additional-update-sources", ClientUpdateRules.Check(settings, Panel)?.Code);
    }

    [Fact]
    public async Task LegacyUpdateSettingsKeepTheirPrimaryAndExportSavedSources()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync().ConfigureAwait(false);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options);
        var migrations = db.GetService<IMigrator>();
        await migrations.MigrateAsync("20261204172000_LocalComponents").ConfigureAwait(false);

        var legacy = ClientUpdateDefaults.Settings with
        {
            IsEnabled = true, Source = ClientUpdateDefaults.Address, Address = "https://primary.example.net/releases",
            Token = "old-test-token", Directory = "/srv/updates", Port = 10443, Path = "old-updates", Default = false,
        };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ClientUpdates (Id, IsEnabled, Source, Address, Token, Directory, Port, Path, IsDefault, UpdatedUtc)
            VALUES (1, {legacy.IsEnabled}, {legacy.Source}, {legacy.Address}, {legacy.Token}, {legacy.Directory},
                    {legacy.Port}, {legacy.Path}, {legacy.Default}, {DateTimeOffset.UtcNow})
            """).ConfigureAwait(false);
        await migrations.MigrateAsync().ConfigureAwait(false);

        var store = new ClientUpdateStore(db);
        var migrated = await store.ReadAsync(CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(legacy, migrated with { AdditionalSources = legacy.AdditionalSources });
        Assert.Empty(migrated.AdditionalSources);

        var primaryPin = new string('a', 64);
        var backupPin = new string('b', 64);
        var additional = new ClientUpdateSource[]
        {
            new("https://backup.example.net/releases", backupPin),
            new("https://archive.example.net/", string.Empty),
        };
        await store.SaveAsync(migrated with { AdditionalSources = additional }, CancellationToken.None).ConfigureAwait(false);

        var reloaded = await store.ReadAsync(CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(legacy, reloaded with { AdditionalSources = legacy.AdditionalSources });
        Assert.Equal(additional, reloaded.AdditionalSources);

        var state = new ClientUpdateState { Current = reloaded, Pin = primaryPin };
        using var services = new ServiceCollection().AddSingleton(state).BuildServiceProvider();
        var peer = Peer("vpn.example.net");
        var offered = await UpdatesOffer.ConfigAsync(
            services, Panel, "vpn.example.net", [peer.Endpoint], peer.Client, CancellationToken.None).ConfigureAwait(false);
        var text = ClientText.Text(peer.Endpoint, peer.Client, updateSources: offered);
        const string prefix = "# AmneziaGeo Update Sources = ";
        var encoded = Assert.Single(text.Split('\n'), line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
        Assert.Matches("^[A-Za-z0-9_-]+$", encoded);

        using var decoded = JsonDocument.Parse(Base64Url.DecodeFromChars(encoded));
        Assert.DoesNotContain(legacy.Token, decoded.RootElement.GetRawText(), StringComparison.Ordinal);
        var sources = Assert.IsType<UpdateSourceFeature[]>(decoded.RootElement.Deserialize<UpdateSourceFeature[]>(JsonSerializerOptions.Web));
        Assert.Equal([
            new UpdateSourceFeature("https://primary.example.net/releases/", false, primaryPin),
            new UpdateSourceFeature("https://backup.example.net/releases/", false, backupPin),
            new UpdateSourceFeature("https://archive.example.net/", false, string.Empty),
        ], sources);
    }

    [Theory]
    [InlineData(0, "10.217.85.1", "10.217.85.2", "iptables-save", "ufw")]
    [InlineData(17851, "[fd85::1]", "fd85::2", "ip6tables-save", "ufw6")]
    public async Task HelloTracksAccessToTheReleasePortWithoutChangingUfw(
        int separate,
        string host,
        string from,
        string command,
        string prefix)
    {
        var panel = Panel with { Port = 17850 };
        var port = separate == 0 ? panel.Port : separate;
        var tools = new Tools();
        var firewall = new TunnelFirewall(tools, NullLogger<TunnelFirewall>.Instance);
        var outside = $":INPUT DROP [0:0]\n-A INPUT -j {prefix}-before-input\n"
            + $"-A {prefix}-user-input -i eth0 -p tcp -m tcp --dport {port} -j ACCEPT\n";
        var allow = $"-A {prefix}-user-input -i ag785 -s {from} -p tcp -m tcp --dport {port} -j ACCEPT\n";
        var denied = $"-A {prefix}-user-input -i ag785 -p tcp -m tcp --dport {port} -j REJECT\n";
        var url = $"https://{host}:{port}/catalog/";
        var backupPin = new string('b', 64);
        var alias = new ClientUpdateSource($"https://{host}:{port}/catalog", "");
        var backup = new ClientUpdateSource("https://backup.example.net/catalog", backupPin);
        var other = new ClientUpdateSource($"https://{host}:17852/files", "");
        var settings = ClientUpdateDefaults.Settings with { IsEnabled = true, Port = separate, Path = "catalog" };
        var certificate = WebCertificate.MadeUp();
        var certificates = new PanelCertificates(certificate);
        var store = new ReleaseStore(_folder.FullName);
        var state = new ClientUpdateState { Current = settings, Store = store, Certificate = certificate };
        var offer = new UpdatesOffer(state, panel, firewall, certificates: certificates);
        var endpoint = ConfigDefaults.Fresh("ag785") with { Address = ["10.217.85.1/24", "fd85::1/64"], Opened = false };
        var client = ClientDefaults.Fresh(1, "mobile") with { Address = ["10.217.85.2/32", "fd85::2/128"] };
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString(host, 443);
        context.Connection.RemoteIpAddress = IPAddress.Parse(from);
        var peer = new HelloPeer(client, endpoint, null, context);
        var ct = CancellationToken.None;

        tools.Answers[command] = new CommandResult(0, outside, "");
        var none = await offer.OfferAsync(peer, ct).ConfigureAwait(false);
        Assert.Null(none);

        state.Current = settings with { AdditionalSources = [alias, backup, other, backup] };
        var blocked = await offer.OfferAsync(peer, ct).ConfigureAwait(false);
        var fallback = Assert.IsType<UpdatesFeature>(blocked);
        Assert.Equal("https://backup.example.net/catalog/", fallback.Url);
        Assert.Equal(backupPin, fallback.Pin);
        Assert.False(fallback.Default);
        Assert.Equal(2, fallback.Sources.Count);
        Assert.Equal(fallback.Url, fallback.Sources[0].Url);
        Assert.Equal($"https://{host}:17852/files/", fallback.Sources[1].Url);

        using var services = new ServiceCollection().AddSingleton(state).AddSingleton(offer).BuildServiceProvider();
        var config = await UpdatesOffer.ConfigAsync(services, panel, host, [endpoint], client, ct).ConfigureAwait(false);
        var decoded = Base64Url.DecodeFromChars(config!);
        var exported = JsonSerializer.Deserialize<UpdateSourceFeature[]>(decoded, JsonSerializerOptions.Web);
        Assert.Equal(fallback.Sources, exported);

        var opened = outside + allow;
        tools.Answers[command] = new CommandResult(0, opened, "");
        var allowed = await offer.OfferAsync(peer, ct).ConfigureAwait(false);
        var restored = Assert.IsType<UpdatesFeature>(allowed);
        Assert.Equal(url, restored.Url);
        Assert.True(restored.Default);
        Assert.Equal(3, restored.Sources.Count);
        var leaf = certificate.Current();
        var hash = leaf.GetCertHash(HashAlgorithmName.SHA256);
        var expected = Convert.ToHexStringLower(hash);
        Assert.Equal(expected, restored.Pin);
        Assert.Equal(fallback.Sources[0], restored.Sources[1]);

        var rejected = outside + denied + allow;
        tools.Answers[command] = new CommandResult(0, rejected, "");
        var again = await offer.OfferAsync(peer, ct).ConfigureAwait(false);
        var limited = Assert.IsType<UpdatesFeature>(again);
        Assert.Equal(fallback.Sources, limited.Sources);

        tools.Answers[command] = new CommandResult(1, "", "permission denied");
        var unknown = await offer.OfferAsync(peer, ct).ConfigureAwait(false);
        var retained = Assert.IsType<UpdatesFeature>(unknown);
        Assert.Equal(url, retained.Url);
        var read = $"{command} -t filter";
        Assert.All(tools.Calls, call => Assert.Equal(read, call));
    }

    [Fact]
    public async Task PanelBindingsOnlyRestrictTheSharedVpnAddress()
    {
        var store = new ReleaseStore(_folder.FullName);
        var settings = ClientUpdateDefaults.Settings with { IsEnabled = true, Path = "catalog" };
        var state = new ClientUpdateState { Current = settings, Store = store };
        var endpoint = new IPEndPoint(IPAddress.Loopback, Panel.Port);
        var plan = new ListenPlan([], [endpoint], []);
        var offer = new UpdatesOffer(state, Panel, listen: plan);
        var peer = Peer("10.217.85.1");
        peer = peer with { Endpoint = peer.Endpoint with { Address = ["10.217.85.1/24"] } };
        var ct = CancellationToken.None;
        var blocked = await offer.OfferAsync(peer, ct).ConfigureAwait(false);
        Assert.Null(blocked);

        state.Current = settings with { Port = 17851 };
        var allowed = await offer.OfferAsync(peer, ct).ConfigureAwait(false);
        var separate = Assert.IsType<UpdatesFeature>(allowed);
        Assert.Equal("https://10.217.85.1:17851/catalog/", separate.Url);

        state.Current = settings;
        var external = Peer("vpn.example.net");
        var outside = await offer.OfferAsync(external, ct).ConfigureAwait(false);
        var named = Assert.IsType<UpdatesFeature>(outside);
        Assert.Equal("https://vpn.example.net:8443/catalog/", named.Url);

        state.Current = settings with { Source = ClientUpdateDefaults.Address, Address = "https://updates.example.net/" };
        var remote = await offer.OfferAsync(peer, ct).ConfigureAwait(false);
        var standalone = Assert.IsType<UpdatesFeature>(remote);
        Assert.Equal("https://updates.example.net/", standalone.Url);
    }

    // A client of an endpoint that asked the hello through the host given.
    private static HelloPeer Peer(string host)
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString(host, PanelDefaults.Port);

        return new HelloPeer(ClientDefaults.Fresh(1, "milena"), ConfigDefaults.Fresh("awg1"), null, context);
    }
}
