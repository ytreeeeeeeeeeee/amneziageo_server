using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using AmneziaGeo.Server.Updates;
using AmneziaGeo.Server.Api.Federation;

namespace AmneziaGeo.Server.Tests;

public sealed partial class ReleaseSyncApiTests
{
    private const string Secondary = "https://github.com/acme/another";
    private const string PrimaryCatalog = "https://api.github.com/repos/ytreeeeeeeeeeee/amneziageo/releases?per_page=100";
    private const string SecondaryCatalog = "https://api.github.com/repos/acme/another/releases?per_page=100";
    private const string TestInstaller = Official + "/releases/download/v2.0.10.0/AmneziaGeo-2.0.10.0-win-x64.exe";

    private sealed record SourceItems(SourceSnapshot[] Items);

    private sealed record SourceSnapshot(
        string Id,
        string Url,
        bool Running,
        bool CanCancel,
        bool Cancelled,
        string? Error,
        DateTimeOffset? LastAttempt,
        DateTimeOffset? LastSuccess,
        FederationReleaseResult? Last);

    [Fact]
    public async Task SourceRunAndCancellationAreScopedToTheSelectedRepository()
    {
        using var bench = new Bench();
        var requests = new GitHubReleaseFeedTests.Requests();
        var app = await EnabledPanelAsync(bench, requests).ConfigureAwait(false);
        await using (app.ConfigureAwait(false))
        {
            using var api = Client(app);
            await SaveSourcesAsync(api, true).ConfigureAwait(false);
            var (primary, secondary) = await ReadSourcesAsync(api).ConfigureAwait(false);
            Assert.NotEqual(primary.Id, secondary.Id);
            var run = $"{Sync}/{primary.Id}/run";
            var cancel = $"{Sync}/{primary.Id}/cancel";
            var otherRun = $"{Sync}/{secondary.Id}/run";
            var otherCancel = $"{Sync}/{secondary.Id}/cancel";
            requests.File(SecondaryCatalog, []).StatusCode = HttpStatusCode.Forbidden;
            await PostAsync(api, otherRun).ConfigureAwait(false);
            var (untouched, failedOther) = await ReadSourcesAsync(api).ConfigureAwait(false);
            Assert.Null(untouched.LastAttempt);
            Assert.Equal("http-403", failedOther.Error);
            Assert.NotNull(failedOther.LastAttempt);
            Assert.Null(failedOther.LastSuccess);

            requests.File(PrimaryCatalog, []).StatusCode = HttpStatusCode.Unauthorized;
            await PostAsync(api, run).ConfigureAwait(false);
            var (failed, other) = await ReadSourcesAsync(api).ConfigureAwait(false);
            Assert.Equal("http-401", failed.Error);
            Assert.NotNull(failed.LastAttempt);
            Assert.Null(failed.LastSuccess);
            Assert.Equal(failedOther.Error, other.Error);
            Assert.Equal(failedOther.LastAttempt, other.LastAttempt);

            var fixture = new GitHubReleaseFeedTests.Fixture("v2.0.10.0");
            var row = fixture.Row();
            requests.Page(PrimaryCatalog, [row]);
            requests.File(fixture.ManifestUrl, fixture.Manifest);
            using var paused = new PausedInstaller();
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(paused) };
            var step = (TestInstaller, response);
            requests.Pending.Enqueue(step);
            var timeout = TimeSpan.FromSeconds(15);
            var transfer = PostAsync(api, run);
            await paused.Reading.Task.WaitAsync(timeout).ConfigureAwait(false);
            var (active, idle) = await ReadSourcesAsync(api).ConfigureAwait(false);
            Assert.True(active.Running);
            Assert.True(active.CanCancel);
            Assert.Null(active.Error);
            Assert.False(idle.Running);
            Assert.False(idle.CanCancel);
            Assert.Equal(failedOther.Error, idle.Error);
            using var wrong = await api.PostAsync(otherCancel, null).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
            var (stillActive, _) = await ReadSourcesAsync(api).ConfigureAwait(false);
            Assert.True(stillActive.Running);
            Assert.False(transfer.IsCompleted);

            await PostAsync(api, cancel).WaitAsync(timeout).ConfigureAwait(false);
            await transfer.WaitAsync(timeout).ConfigureAwait(false);
            var (stopped, unchanged) = await ReadSourcesAsync(api).ConfigureAwait(false);
            Assert.True(stopped.Cancelled);
            Assert.False(stopped.Running);
            Assert.False(stopped.CanCancel);
            Assert.Null(stopped.LastSuccess);
            Assert.Null(stopped.Error);
            Assert.False(unchanged.Cancelled);
            Assert.Equal(failedOther.Error, unchanged.Error);
            using var inactive = await api.PostAsync(cancel, null).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Conflict, inactive.StatusCode);

            requests.NotModified();
            requests.File(TestInstaller, fixture.Bytes);
            await PostAsync(api, run).WaitAsync(timeout).ConfigureAwait(false);
            var (completed, previous) = await ReadSourcesAsync(api).ConfigureAwait(false);
            Assert.False(completed.Running);
            Assert.False(completed.Cancelled);
            Assert.Null(completed.Error);
            Assert.Equal(1, completed.Last?.Downloaded);
            Assert.NotNull(completed.LastAttempt);
            Assert.NotNull(completed.LastSuccess);
            Assert.Equal(failedOther.Error, previous.Error);
            Assert.Equal(failedOther.LastAttempt, previous.LastAttempt);
            Assert.Empty(requests.Pending);
            await app.StopAsync().ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task DisabledSourceIsRejectedIndividuallyAndSkippedInTheCombinedRun()
    {
        using var bench = new Bench();
        var requests = new GitHubReleaseFeedTests.Requests();
        var app = await EnabledPanelAsync(bench, requests).ConfigureAwait(false);
        await using (app.ConfigureAwait(false))
        {
            using var api = Client(app);
            await SaveSourcesAsync(api, false).ConfigureAwait(false);
            var (_, disabled) = await ReadSourcesAsync(api).ConfigureAwait(false);
            var run = $"{Sync}/{disabled.Id}/run";
            using var denied = await api.PostAsync(run, null).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);

            var fixture = new GitHubReleaseFeedTests.Fixture("v2.0.10.0");
            var row = fixture.Row();
            requests.Page(PrimaryCatalog, [row]);
            requests.File(fixture.ManifestUrl, fixture.Manifest);
            requests.File(TestInstaller, fixture.Bytes);
            var combined = await PostAsync(api, Sync).ConfigureAwait(false);
            Assert.Equal(1, combined.Last?.Downloaded);
            Assert.Equal(0, combined.Last?.Failed);
            var (successful, untouched) = await ReadSourcesAsync(api).ConfigureAwait(false);
            Assert.Equal(1, successful.Last?.Downloaded);
            Assert.NotNull(successful.LastSuccess);
            Assert.Equal(disabled.Id, untouched.Id);
            Assert.Null(untouched.LastAttempt);
            Assert.Null(untouched.LastSuccess);
            Assert.Null(untouched.Last);
            Assert.Null(untouched.Error);
            Assert.Empty(requests.Pending);
            await app.StopAsync().ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task EnablingAnotherAutomaticSourceDoesNotRestartTheFirstOne()
    {
        const string path = "/feed/sync";
        var requests = new GitHubReleaseFeedTests.Requests();
        var directory = _folder.FullName;
        var store = new ReleaseStore(directory);
        var token = UpdateToken.Make();
        var app = await StandaloneAsync(store, token, requests).ConfigureAwait(false);
        await using (app.ConfigureAwait(false))
        {
            using var api = Client(app);
            api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var first = new GitHubReleaseSource(Official, true, false) { Automatic = true };
            var second = new GitHubReleaseSource(Secondary, true, false) { Automatic = false };
            requests.File(PrimaryCatalog, []).StatusCode = HttpStatusCode.Forbidden;
            var initial = await ConfigureAsync(second).ConfigureAwait(false);
            var previous = Assert.Single(initial.Items, item => item.Url == Official);
            Assert.Equal("http-403", previous.Error);
            Assert.Null(initial.Items.Single(item => item.Url == Secondary).LastAttempt);

            requests.File(SecondaryCatalog, []).StatusCode = HttpStatusCode.Unauthorized;
            var automatic = second with { Automatic = true };
            var updated = await ConfigureAsync(automatic).ConfigureAwait(false);
            var untouched = Assert.Single(updated.Items, item => item.Url == Official);
            Assert.Equal(previous.LastAttempt, untouched.LastAttempt);
            Assert.Equal(previous.Error, untouched.Error);
            var changed = Assert.Single(updated.Items, item => item.Url == Secondary);
            Assert.Equal("http-401", changed.Error);
            Assert.Empty(requests.Pending);
            await app.StopAsync().ConfigureAwait(false);

            async Task<ReleaseSyncStatus> ConfigureAsync(GitHubReleaseSource extra)
            {
                var settings = new ReleaseSyncSetting(false, [first, extra]);
                using var saved = await api.PutAsJsonAsync(path, settings).ConfigureAwait(false);
                saved.EnsureSuccessStatusCode();
                using var timeout = new CancellationTokenSource(15000);
                while (true)
                {
                    var state = await api.GetFromJsonAsync<ReleaseSyncStatus>(path, timeout.Token).ConfigureAwait(false);
                    Assert.NotNull(state);
                    if (!state.Running)
                    {
                        return state;
                    }

                    await Task.Delay(20, timeout.Token).ConfigureAwait(false);
                }
            }
        }
    }

    private static async Task SaveSourcesAsync(
        HttpClient api,
        bool enableSecondary)
    {
        var primary = new { url = Official, stable = true, beta = false, enabled = true };
        var secondary = new { url = Secondary, stable = true, beta = false, enabled = enableSecondary };
        var settings = new { automatic = false, github = new[] { primary, secondary } };
        using var saved = await api.PutAsJsonAsync(Sync, settings).ConfigureAwait(false);
        saved.EnsureSuccessStatusCode();
    }

    private static async Task<(SourceSnapshot Primary, SourceSnapshot Secondary)> ReadSourcesAsync(HttpClient api)
    {
        var status = await api.GetFromJsonAsync<SourceItems>(Sync).ConfigureAwait(false);
        Assert.NotNull(status);
        var primary = Assert.Single(status.Items, item => item.Url == Official);
        var secondary = Assert.Single(status.Items, item => item.Url == Secondary);
        Assert.NotEmpty(primary.Id);
        Assert.NotEmpty(secondary.Id);
        return (primary, secondary);
    }
}
