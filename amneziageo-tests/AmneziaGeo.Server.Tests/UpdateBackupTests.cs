using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AmneziaGeo.Server.Api.Updates;
using AmneziaGeo.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AmneziaGeo.Server.Tests;

public sealed class UpdateBackupTests : IDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("ag-update-backups-");

    [Fact]
    public void NewAndLegacyCopiesAreListedInDateOrder()
    {
        var old = Copy("20261130-140506-database.a12345", "native:releases/prior");
        var recent = Copy("20261201-140506-database.b12345", "native:releases/present");
        var created = new DateTimeOffset(2026, 12, 1, 14, 5, 6, TimeSpan.Zero);
        var installed = new DateTimeOffset(2026, 12, 1, 14, 9, 0, TimeSpan.Zero);
        var metadata = Path.Combine(recent, "update.json");
        File.WriteAllText(metadata, """{"installedAt":"2026-12-01T14:09:00Z","from":"2.0.1.0","to":"2.0.2.0"}""");
        var oldSize = new DirectoryInfo(old).GetFiles().Sum(file => file.Length);
        File.WriteAllText(Path.Combine(recent, "server.db-wal"), "wal");
        var other = Path.Combine(_data.FullName, "backup", "20261204-000000-by-hand");
        Directory.CreateDirectory(other);

        var copies = UpdateBackups.List(_data.FullName);

        Assert.Collection(copies, copy =>
        {
            Assert.Equal(Path.GetFileName(recent), copy.Id);
            Assert.Equal(created, copy.CreatedAt);
            Assert.Equal(installed, copy.InstalledAt);
            Assert.Equal("2.0.1.0", copy.From);
            Assert.Equal("2.0.2.0", copy.To);
            Assert.Equal(new DirectoryInfo(recent).GetFiles().Sum(file => file.Length), copy.Bytes);
        }, copy =>
        {
            var previous = new DateTimeOffset(2026, 11, 30, 14, 5, 6, TimeSpan.Zero);
            Assert.Equal(previous, copy.CreatedAt);
            Assert.Equal(previous, copy.InstalledAt);
            Assert.Null(copy.From);
            Assert.Equal("prior", UpdateBackups.PackageRelease(copy));
            Assert.Null(copy.To);
            Assert.Equal(oldSize, copy.Bytes);
        });
    }

    [Fact]
    public void ALinkedFolderAndTraversalAreRejected()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var real = Copy("20261130-140506-database.a12345", "native:releases/prior");
        const string id = "20261201-140506-database.linked";
        Directory.CreateSymbolicLink(Path.Combine(_data.FullName, "backup", id), real);
        Assert.Null(UpdateBackups.Find(_data.FullName, id));
        Assert.Null(UpdateBackups.Find(_data.FullName, "../" + Path.GetFileName(real)));
        Assert.Single(UpdateBackups.List(_data.FullName));

        File.CreateSymbolicLink(Path.Combine(real, "server.db-wal"), Path.Combine(real, "missing-file"));
        Assert.False(UpdateBackups.Find(_data.FullName, Path.GetFileName(real))?.HasDatabase);
    }

    [Fact]
    public void ARunningOperationExcludesDeletionAndRollback()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var path = Copy("20261130-140506-database.a12345", "native:releases/prior");
        using var operation = UpdateOperation.Enter(_data.FullName);

        Assert.True(UpdateOperation.IsBusy(_data.FullName));
        Assert.Throws<UpdateBusyException>(() => UpdateOperation.Enter(_data.FullName));
        Assert.True(Directory.Exists(path));
    }

    [Fact]
    public void DeletingASnapshotOnlyDropsABindingThatPointsToIt()
    {
        const string identity = "native:releases/prior";
        var first = Copy("20261130-140506-database.a12345", identity);
        var second = Copy("20261201-140506-database.b12345", identity);
        var bindings = Directory.CreateDirectory(Path.Combine(_data.FullName, "rollback"));
        var binding = Path.Combine(bindings.FullName, ReleaseDatabases.Key(identity));
        File.WriteAllText(binding, $"{identity}\nbackup/{Path.GetFileName(second)}\n");

        var old = UpdateBackups.Find(_data.FullName, Path.GetFileName(first))!;
        UpdateBackups.Delete(old);
        UpdateBackups.DropBinding(_data.FullName, old);
        Assert.Equal(second, ReleaseDatabases.Find(_data.FullName, identity));

        var newest = UpdateBackups.Find(_data.FullName, Path.GetFileName(second))!;
        UpdateBackups.Delete(newest);
        UpdateBackups.DropBinding(_data.FullName, newest);
        Assert.False(File.Exists(binding));
        Assert.Empty(UpdateBackups.List(_data.FullName));
    }

    [Fact]
    public void ASelectedImageUsesItsRetainedTagInTheSameRepository()
    {
        var place = new DockerPlace("container", "local/panel:2.0.2.0", "compose", "/somewhere", [], "panel", "data", "socket");
        var image = JsonNode.Parse(
            """
            {"Id":"sha256:retained","Config":{"Labels":{"org.opencontainers.image.version":"2.0.1.4"}},
             "RepoTags":["other/panel:2.0.1.4","local/panel:retained"]}
            """)!;

        var target = UpdateCenter.DockerBackupTarget(place, image, "sha256:retained");

        Assert.Equal(new BackupTarget("2.0.1.4", "local/panel:retained", "retained"), target);
        Assert.Null(UpdateCenter.DockerBackupTarget(place, image, "sha256:other"));
        Assert.Null(UpdateCenter.DockerBackupTarget(place with { Build = "sha256:retained" }, image, "sha256:retained"));
    }

    [Fact]
    public void RollbackIsSuccessfulOnlyOnTheRequestedVersionAfterTheHelperFinishes()
    {
        var journal = new UpdateJournal(_data.FullName);
        var start = DateTimeOffset.UtcNow;
        var from = new Version(2, 0, 3, 0);
        var to = new Version(2, 0, 2, 0);
        journal.Begin(new UpdateRecord(from.ToString(), to.ToString(), UpdateModes.Docker, start, Rollback: true));

        Assert.Equal(UpdateJournal.Running, journal.Read(to, start)?.State);
        File.WriteAllText(journal.ExitOf(to.ToString()), "");
        Assert.Equal(UpdateJournal.Running, journal.Read(to, start)?.State);
        Assert.Equal(UpdateJournal.Failed, journal.Read(to, start.AddHours(1))?.State);
        File.WriteAllText(journal.ExitOf(to.ToString()), "0\n");
        Assert.Equal(UpdateJournal.Failed, journal.Read(from, start)?.State);
        Assert.Equal(UpdateJournal.Done, journal.Read(to, start)?.State);
    }

    [Theory]
    [InlineData("", 401, 401)]
    [InlineData(Scopes.ReadState, 403, 403)]
    [InlineData(Scopes.ReadBackup, 200, 403)]
    [InlineData(Scopes.ManageAccess, 200, 403)]
    [InlineData(Scopes.ManageUpdates, 200, 204)]
    public async Task BackupRoutesEnforceSeparateReadAndWritePermissions(string scope, int list, int delete)
    {
        var path = Copy("20261130-140506-database.a12345", "native:releases/prior");
        var second = Copy("20261201-140506-database.b12345", "native:releases/prior");
        UpdateBackups.MarkInstalled(second, "2.0.2.18", "2.0.3.1");
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton(services =>
            new UpdateCenter(new UpdateOptions { Directory = Path.Combine(_data.FullName, "update") },
                services.GetRequiredService<IHttpClientFactory>(), TimeProvider.System,
                services.GetRequiredService<ILogger<UpdateCenter>>(), services.GetRequiredService<IServiceScopeFactory>(),
                _data.FullName, UpdateModes.Manual));
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (scope.Length > 0)
            {
                context.Items["amneziageo.caller"] = new Principal(1, "tester", AuthScheme.Password, 1, new HashSet<string> { scope }, "tester");
            }

            await next(context).ConfigureAwait(false);
        });
        app.MapUpdates();
        await app.StartAsync().ConfigureAwait(false);
        try
        {
            using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            const string backups = "/api/update/backups";
            using var listing = await api.GetAsync(backups).ConfigureAwait(false);
            Assert.Equal((HttpStatusCode)list, listing.StatusCode);
            if (listing.IsSuccessStatusCode)
            {
                var response = await listing.Content.ReadFromJsonAsync<UpdateBackupsResponse>().ConfigureAwait(false);
                Assert.Equal(2, response?.Items.Count);
                Assert.False(response?.Busy);
                var items = response!.Items;
                var created = new DateTimeOffset(2026, 12, 1, 14, 5, 6, TimeSpan.Zero);
                Assert.Equal(created, items[0].CreatedAt);
                Assert.Equal("2.0.2.18", items[0].From);
                Assert.Equal("2.0.3.1", items[0].To);
                Assert.Null(items[1].From);
                Assert.All(items, item => Assert.False(item.CanRollback));
            }

            var endpoint = backups + "/" + Path.GetFileName(path);
            if (delete == 204 && OperatingSystem.IsLinux())
            {
                using var operation = UpdateOperation.Enter(_data.FullName);
                var held = await api.GetFromJsonAsync<UpdateBackupsResponse>(backups).ConfigureAwait(false);
                using var busyDelete = await api.DeleteAsync(endpoint).ConfigureAwait(false);
                using var busyRollback = await api.PostAsync(endpoint + "/rollback", null).ConfigureAwait(false);
                Assert.True(held?.Busy);
                Assert.Equal(HttpStatusCode.Conflict, busyDelete.StatusCode);
                Assert.Equal(HttpStatusCode.Conflict, busyRollback.StatusCode);
            }

            using var rolling = await api.PostAsync(endpoint + "/rollback", null).ConfigureAwait(false);
            Assert.Equal(delete == 204 ? HttpStatusCode.Conflict : (HttpStatusCode)delete, rolling.StatusCode);
            using var deleted = await api.DeleteAsync(endpoint).ConfigureAwait(false);
            Assert.Equal((HttpStatusCode)delete, deleted.StatusCode);
            Assert.Equal(delete != 204, Directory.Exists(path));
            Assert.True(Directory.Exists(second));
        }
        finally
        {
            await app.StopAsync().ConfigureAwait(false);
        }
    }

    public void Dispose() => _data.Delete(recursive: true);

    private string Copy(string id, string identity)
    {
        var path = Directory.CreateDirectory(Path.Combine(_data.FullName, "backup", id)).FullName;
        File.WriteAllText(Path.Combine(path, "build"), identity + "\n");
        File.WriteAllText(Path.Combine(path, "server.db"), "fixture");
        return path;
    }
}
