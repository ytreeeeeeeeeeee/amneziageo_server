using System.Text.Json;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Dal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

#pragma warning disable xUnit1030

namespace AmneziaGeo.Server.Tests;

public sealed class CertificateCatalogTests
{
    private const string Previous = "20261203123000_TemplateRoutingDns";
    private const string Catalog = "20261203170000_CertificateCatalog";

    [Fact]
    public async Task LegacyFilesAreCollectedWithoutChangingListenersAndSurviveRollback()
    {
        await using var fixture = new Fixture();
        var migrator = fixture.Db.GetService<IMigrator>();
        await migrator.MigrateAsync(Previous).ConfigureAwait(false);
        await fixture.Db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Panel (Id, Listen, Domains, Port, Opened, Path, Certificate, CertificateKey, Language, Prereleases, NameTemplate, UpdatedUtc)
            VALUES (1, '', '', 443, 0, '', '/old/panel.pem', '/old/panel.key', '', 0, '', '2026-12-03 12:00:00+00:00');
            """).ConfigureAwait(false);
        fixture.Db.Add(new SubscriptionEntity { Id = 1, Port = 9443, Separate = true, Certificate = "/old/panel.pem", CertificateKey = "/old/panel.key" });
        fixture.Db.Add(new TransportProxyEntity { Id = 3, Name = "Combined", Certificate = "/old/combined.pem", Host = "proxy.example.test", Port = 443 });
        fixture.Db.Add(new TransportProxyEntity { Id = 4, Name = "Inherited", Certificate = "", Host = "other.example.test", Port = 443 });
        await fixture.Db.SaveChangesAsync().ConfigureAwait(false);
        fixture.Db.ChangeTracker.Clear();

        await migrator.MigrateAsync(Catalog).ConfigureAwait(false);
        Assert.False(fixture.Db.Database.HasPendingModelChanges());
        var catalog = await fixture.Catalog.ListAsync(CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(["/old/panel.pem", "/old/combined.pem"], catalog.Select(one => one.ChainPath));
        Assert.Empty(await fixture.Catalog.BindingsAsync(CancellationToken.None).ConfigureAwait(false));
        var proxyFiles = await fixture.Catalog.ReadFilesAsync(catalog[1].Id, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal("/old/combined.pem", proxyFiles!.KeyPath);
        var panelFiles = await fixture.Catalog.ReadFilesAsync(catalog[0].Id, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal("/old/panel.key", panelFiles!.KeyPath);
        Assert.DoesNotContain("/old/panel.key", JsonSerializer.Serialize(panelFiles));

        await migrator.MigrateAsync(Previous).ConfigureAwait(false);
        var panel = PanelStore.Held(fixture.Db.Database.GetDbConnection().DataSource)!;
        var subscription = await fixture.Db.Subscription.AsNoTracking().SingleAsync().ConfigureAwait(false);
        var proxy = await fixture.Db.TransportProxies.AsNoTracking().SingleAsync(one => one.Id == 3).ConfigureAwait(false);
        Assert.Equal(443, panel.Port);
        Assert.Equal("/old/panel.pem", panel.Certificate);
        Assert.Equal("/old/panel.key", panel.CertificateKey);
        Assert.Equal(9443, subscription.Port);
        Assert.True(subscription.Separate);
        Assert.Equal("/old/panel.pem", subscription.Certificate);
        Assert.Equal("/old/combined.pem", proxy.Certificate);
        Assert.Empty(proxy.CertificateKey);
    }

    [Fact]
    public async Task AReplacementChecksThePairAndEveryAssignedServerNameBeforeWriting()
    {
        await using var fixture = new Fixture();
        await fixture.Db.Database.MigrateAsync().ConfigureAwait(false);
        var original = fixture.Issue("original", "first.example.test", "second.example.test");
        var incomplete = fixture.Issue("incomplete", "first.example.test");
        var code = await fixture.Catalog.AddAsync("Original", original.Chain, incomplete.Key, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal("certificate-unreadable", code.Code);
        Assert.Empty(await fixture.Catalog.ListAsync(CancellationToken.None).ConfigureAwait(false));

        var id = await fixture.AddAsync("Original", original).ConfigureAwait(false);
        Assert.True((await fixture.Catalog.BindAsync(new(id, TlsTransport.Tcp, "*", 443, "first.example.test"), CancellationToken.None)
            .ConfigureAwait(false)).IsOk);
        Assert.True((await fixture.Catalog.BindAsync(new(id, TlsTransport.Udp, "::", 443, "second.example.test"), CancellationToken.None)
            .ConfigureAwait(false)).IsOk);

        var failed = await fixture.Catalog.ReplaceAsync(id, "Wrong", incomplete.Chain, incomplete.Key, CancellationToken.None)
            .ConfigureAwait(false);
        Assert.Equal("certificate-name-mismatch", failed.Code);
        Assert.Equal("second.example.test", Assert.Single(failed.Bindings!).ServerName);
        var held = await fixture.Catalog.ReadAsync(id, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal("Original", held!.Name);
        Assert.Equal(original.Chain, held.ChainPath);
        var complete = fixture.Issue("complete", "first.example.test", "second.example.test");
        var replaced = await fixture.Catalog.ReplaceAsync(id, "New", complete.Chain, complete.Key, CancellationToken.None)
            .ConfigureAwait(false);
        Assert.True(replaced.IsOk);
        Assert.Equal(id, replaced.Record!.Id);
        Assert.Equal(complete.Chain, replaced.Record.ChainPath);
        Assert.Equal(2, replaced.Bindings!.Count);
    }

    [Fact]
    public async Task AssignmentsRequireThePreviousIdentityForAtomicReplacementAndRestrictDeletion()
    {
        await using var fixture = new Fixture();
        await fixture.Db.Database.MigrateAsync().ConfigureAwait(false);
        var first = await fixture.AddAsync("First", fixture.Issue("first", "front.example.test")).ConfigureAwait(false);
        var second = await fixture.AddAsync("Second", fixture.Issue("second", "front.example.test")).ConfigureAwait(false);

        var original = new CertificateBinding(first, TlsTransport.Tcp, "::ffff:192.0.2.1", 443, "FRONT.example.test.");
        var replacement = new CertificateBinding(second, TlsTransport.Tcp, "192.0.2.1", 443, "front.example.test");
        Assert.True((await fixture.Catalog.BindAsync(original, CancellationToken.None).ConfigureAwait(false)).IsOk);
        Assert.Equal("certificate-in-use", (await fixture.Catalog.DeleteAsync(first, CancellationToken.None).ConfigureAwait(false)).Code);
        Assert.Equal("certificate-binding-conflict",
            (await fixture.Catalog.BindAsync(replacement, CancellationToken.None).ConfigureAwait(false)).Code);
        Assert.Equal("certificate-binding-conflict",
            (await fixture.Catalog.BindAsync(replacement, CancellationToken.None, 99).ConfigureAwait(false)).Code);
        Assert.Equal(first, Assert.Single(await fixture.Catalog.BindingsAsync(CancellationToken.None).ConfigureAwait(false)).CertificateId);
        Assert.True((await fixture.Catalog.BindAsync(replacement, CancellationToken.None, first).ConfigureAwait(false)).IsOk);
        Assert.True((await fixture.Catalog.BindAsync(replacement, CancellationToken.None, first).ConfigureAwait(false)).IsOk);
        Assert.Equal(replacement, Assert.Single(await fixture.Catalog.BindingsAsync(CancellationToken.None).ConfigureAwait(false)));
        Assert.Equal("certificate-binding-conflict",
            (await fixture.Catalog.UnbindAsync(original, CancellationToken.None).ConfigureAwait(false)).Code);
        Assert.True((await fixture.Catalog.DeleteAsync(first, CancellationToken.None).ConfigureAwait(false)).IsOk);
        Assert.True((await fixture.Catalog.UnbindAsync(replacement, CancellationToken.None).ConfigureAwait(false)).IsOk);
        Assert.True((await fixture.Catalog.DeleteAsync(second, CancellationToken.None).ConfigureAwait(false)).IsOk);
        Assert.Empty(await fixture.Catalog.ListAsync(CancellationToken.None).ConfigureAwait(false));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("ag794-catalog-").FullName;

        public AppDbContext Db { get; }
        public CertificateCatalogStore Catalog { get; }

        /// <summary>
        /// ctor
        /// </summary>
        public Fixture()
        {
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_folder, "catalog.db"),
                Pooling = false,
            };
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection.ToString()).Options);
            Catalog = new CertificateCatalogStore(Db, NullLogger<CertificateCatalogStore>.Instance);
        }

        public (string Chain, string Key) Issue(string prefix, params string[] identities)
        {
            var material = CertificateMaterial.Issue(prefix, identities, 10, DateTimeOffset.UtcNow);
            var chain = Path.Combine(_folder, prefix + ".pem");
            var key = Path.Combine(_folder, prefix + ".key");
            File.WriteAllText(chain, material.Chain);
            File.WriteAllText(key, material.PrivateKey);
            return (chain, key);
        }

        public async Task<long> AddAsync(string name, (string Chain, string Key) material)
        {
            var result = await Catalog.AddAsync(name, material.Chain, material.Key, CancellationToken.None).ConfigureAwait(false);
            Assert.True(result.IsOk, result.Message);
            return result.Record!.Id;
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync().ConfigureAwait(false);
            Directory.Delete(_folder, true);
        }
    }
}
