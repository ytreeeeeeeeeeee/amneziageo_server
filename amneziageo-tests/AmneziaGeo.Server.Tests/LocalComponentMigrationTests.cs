using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Tests;

public sealed class LocalComponentMigrationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RegistersTheComponentsOfAnExistingPanelOnly(bool existing)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync().ConfigureAwait(false);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var db = new AppDbContext(options);
        var migrations = db.GetService<IMigrator>();
        var panel = new PanelStore(db);
        var subscriptions = new SubscriptionStore(db);
        var updates = new ClientUpdateStore(db);

        var settings = PanelDefaults.Settings with { Path = "admin-panel" };
        var subscription = SubscriptionDefaults.Settings with
        {
            IsEnabled = false,
            Separate = true,
            Port = 10443,
            Path = "original-feed",
            Certificate = "/etc/tls/feed.pem",
            CertificateKey = "/etc/tls/feed.key",
        };
        var update = ClientUpdateDefaults.Settings with
        {
            IsEnabled = true,
            Port = 11443,
            Path = "original-releases",
            Token = "test-update-token",
            Directory = "/var/lib/updates",
        };

        if (existing)
        {
            await migrations.MigrateAsync().ConfigureAwait(false);
            await panel.SeedAsync(settings, CancellationToken.None).ConfigureAwait(false);
            await subscriptions.SaveAsync(subscription, CancellationToken.None).ConfigureAwait(false);
            await updates.SaveAsync(update, CancellationToken.None).ConfigureAwait(false);
            await migrations.MigrateAsync("20261204133000_InboundAccess").ConfigureAwait(false);
            db.ChangeTracker.Clear();
        }

        await migrations.MigrateAsync().ConfigureAwait(false);
        await panel.SeedAsync(settings, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(existing, await panel.HasLocalComponentsAsync(CancellationToken.None).ConfigureAwait(false));

        var saved = await panel.SaveAsync(settings with { Language = "ru" }, CancellationToken.None).ConfigureAwait(false);
        Assert.True(saved.IsOk);
        await migrations.MigrateAsync().ConfigureAwait(false);
        Assert.Equal(existing, await panel.HasLocalComponentsAsync(CancellationToken.None).ConfigureAwait(false));
        Assert.Equal(1, await db.Panel.CountAsync().ConfigureAwait(false));

        if (existing)
        {
            var held = await subscriptions.ReadAsync(CancellationToken.None).ConfigureAwait(false);
            Assert.Equal(subscription with { Listen = held.Listen, Domains = held.Domains }, held);
            Assert.Equal(update, await updates.ReadAsync(CancellationToken.None).ConfigureAwait(false));
        }
    }
}
