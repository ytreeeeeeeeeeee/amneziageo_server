using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AmneziaGeo.Server.Tests;

public sealed partial class ReleaseSyncApiTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CancellingAMirrorTransferStopsTheDownloadAndReleasesTheLock(
        bool standalone,
        bool automatic)
    {
        const string tag = "v2.0.10.0";
        const string installer = Official + "/releases/download/" + tag + "/AmneziaGeo-2.0.10.0-win-x64.exe";
        var requests = new GitHubReleaseFeedTests.Requests();
        var fixture = new GitHubReleaseFeedTests.Fixture(tag);
        var row = fixture.Row();
        requests.Page("https://api.github.com/repos/ytreeeeeeeeeeee/amneziageo/releases?per_page=100", [row]);
        requests.File(fixture.ManifestUrl, fixture.Manifest);
        using var paused = new PausedInstaller();
        var interrupted = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(paused) };
        var first = (installer, interrupted);
        requests.Pending.Enqueue(first);
        requests.NotModified();
        requests.File(installer, fixture.Bytes);

        var token = UpdateToken.Make();
        var directory = _folder.FullName;
        var store = new ReleaseStore(directory);
        await store.CreateAsync("2.0.9.0", "stable", null, default).ConfigureAwait(false);
        using var bench = new Bench();
        var app = standalone
            ? await StandaloneAsync(store, token, requests).ConfigureAwait(false)
            : await EnabledPanelAsync(bench, requests).ConfigureAwait(false);
        await using (app.ConfigureAwait(false))
        {
            using var admin = Client(app);
            if (standalone)
            {
                admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            var path = standalone ? "/feed/sync" : Sync;
            var cancel = path + "/cancel";
            var repository = new GitHubReleaseSource(Official, true, false);
            var update = new ReleaseSyncSetting(automatic, [repository]);
            using var saved = await admin.PutAsJsonAsync(path, update).ConfigureAwait(false);
            saved.EnsureSuccessStatusCode();
            var manual = automatic ? null : PostAsync(admin, path);
            var timeout = TimeSpan.FromSeconds(15);
            await paused.Reading.Task.WaitAsync(timeout).ConfigureAwait(false);
            var running = await admin.GetFromJsonAsync<ReleaseSyncStatus>(path).ConfigureAwait(false);
            Assert.True(running!.Running);
            Assert.True(running.CanCancel);
            if (standalone)
            {
                using var guest = Client(app);
                using var denied = await guest.PostAsync(cancel, null).ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            }

            var cancelled = await PostAsync(admin, cancel).WaitAsync(timeout).ConfigureAwait(false);
            Assert.False(cancelled.Running);
            Assert.False(cancelled.CanCancel);
            Assert.True(cancelled.Cancelled);
            Assert.Null(cancelled.Last);
            if (manual is not null)
            {
                var response = await manual.WaitAsync(timeout).ConfigureAwait(false);
                Assert.True(response.Cancelled);
            }

            var root = Path.Combine(directory, ReleaseStore.Folder);
            var stages = Directory.GetDirectories(root, ".federation-stage-*");
            Assert.Empty(stages);
            var previous = store.List(1, 10);
            Assert.Equal(1, previous.Total);
            using var inactive = await admin.PostAsync(cancel, null).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Conflict, inactive.StatusCode);

            var retry = await PostAsync(admin, path).WaitAsync(timeout).ConfigureAwait(false);
            Assert.False(retry.Cancelled);
            Assert.Equal(1, retry.Last?.Downloaded);
            var latest = store.Latest("stable");
            Assert.Equal(tag, latest?.Tag);
            Assert.Empty(requests.Pending);
            await app.StopAsync().ConfigureAwait(false);
        }
    }

    private async Task<WebApplication> EnabledPanelAsync(
        Bench bench,
        HttpMessageHandler handler)
    {
        var store = new ClientUpdateStore(bench.Db);
        var token = UpdateToken.Make();
        var settings = new ClientUpdateSettings
        {
            IsEnabled = true, Directory = _folder.FullName, Path = "feed", Token = token,
        };
        await store.SaveAsync(settings, default).ConfigureAwait(false);
        return await PanelAsync(bench, handler).ConfigureAwait(false);
    }

    private static async Task<WebApplication> StandaloneAsync(
        ReleaseStore store,
        string token,
        HttpMessageHandler handler)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await builder.AddStandaloneUpdateFederationAsync(store, default).ConfigureAwait(false);
        builder.Services.AddHttpClient<GitHubReleaseFeed>().ConfigurePrimaryHttpMessageHandler(() => handler);
        var app = builder.Build();
        app.MapStandaloneReleaseSync("/feed", token);
        await app.StartAsync().ConfigureAwait(false);
        return app;
    }

    private sealed class PausedInstaller : MemoryStream
    {
        internal TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (Position == 0)
            {
                buffer.Span[0] = 77;
                Position = 1;
                return 1;
            }

            Reading.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override long Length => 128;
    }
}
