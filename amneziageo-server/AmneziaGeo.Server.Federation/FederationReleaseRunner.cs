using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection.Extensions;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Updates;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed partial class ReleaseSyncState
{
    private sealed record Summary(string Directory, FederationReleaseResult? Result);

    private readonly Lock _gate = new();
    private CancellationTokenSource? _active;
    private TaskCompletionSource? _completion;

    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(1);
    private Summary? _last;
    private int _busy;
    private int _pending;
    private volatile bool _watching;
    private long _nextCheck;

    internal void Invalidate()
    {
        Volatile.Write(ref _last, null);
        Volatile.Write(ref _nextCheck, 0);
    }

    internal bool Due(DateTimeOffset now) => now.UtcTicks >= Volatile.Read(ref _nextCheck);

    internal void Schedule(DateTimeOffset now)
    {
        var next = now.AddHours(1);
        lock (_gate)
        {
            foreach (var due in _due.Values)
            {
                if (due > now && due < next)
                {
                    next = due;
                }
            }

            Volatile.Write(ref _nextCheck, next.UtcTicks);
        }
    }

    internal bool Running => Volatile.Read(ref _busy) != 0 || Volatile.Read(ref _pending) != 0;

    internal bool Start() => Interlocked.CompareExchange(ref _busy, 1, 0) == 0;

    internal void Finish() => Volatile.Write(ref _busy, 0);

    internal bool CanCancel => Volatile.Read(ref _active) is { IsCancellationRequested: false };

    internal bool StartTransfer(CancellationTokenSource source)
    {
        lock (_gate)
        {
            if (!Start())
            {
                return false;
            }

            Volatile.Write(ref _active, source);
            return true;
        }
    }

    internal Task? CancelAsync(string? id = null)
    {
        lock (_gate)
        {
            if (_active is null)
            {
                return null;
            }

            if (id is not null)
            {
                if (!_requests.TryGetValue(id, out var item))
                {
                    return null;
                }

                if (_requests.Count > 1)
                {
                    return item.CancelAsync();
                }
            }

            _completion ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var callbacks = _active.CancelAsync();
            return Task.WhenAll(callbacks, _completion.Task);
        }
    }

    internal void FinishTransfer()
    {
        lock (_gate)
        {
            foreach (var (id, request) in _requests)
            {
                if (request.IsCancellationRequested)
                {
                    _items[id] = _items[id] with { Cancelled = true };
                }

                request.Dispose();
            }

            _requests.Clear();
            Volatile.Write(ref _active, null);
            Finish();
            _completion?.TrySetResult();
            _completion = null;
        }
    }

    internal void Wake()
    {
        if (_watching)
        {
            Volatile.Write(ref _pending, 1);
        }

        _wake.Writer.TryWrite(true);
    }

    internal void Dequeued() => Volatile.Write(ref _pending, 0);

    internal ValueTask<bool> WaitAsync(CancellationToken ct)
    {
        _watching = true;
        return _wake.Reader.ReadAsync(ct);
    }

    internal void Report(ReleaseStore local, FederationReleaseResult? result)
    {
        var summary = new Summary(local.Directory, result);
        Volatile.Write(ref _last, summary);
    }

    internal (FederationReleaseResult? Result, bool Cancelled) Last(ReleaseStore? local) =>
        Volatile.Read(ref _last) is { } last && last.Directory == local?.Directory
            ? (last.Result, last.Result is null)
            : default;
}

internal sealed record ReleaseSourceCatalogs(
    FederationReleaseSource[] Offers,
    Dictionary<Guid, string> Owners,
    Dictionary<string, (string Code, string? Channel)> Errors,
    string[] Failures);

internal sealed class FederationReleaseRunner
{
    private readonly FederationStore store;
    private readonly FederationSync sync;
    private readonly FederationOperations operations;
    private readonly FederationUpdateTransfer transfer;
    private readonly Func<ReleaseStore?> releases;
    private readonly ReleaseSyncState state;
    private readonly TimeProvider time;
    private readonly ILogger<FederationReleaseRunner> logger;
    private readonly ReleaseSyncConfiguration configuration;
    private readonly ReleaseLinkedSources linked;
    private readonly GitHubReleaseFeed github;
    private readonly ServerReleaseFeed servers;
    private readonly FederationChanges? changes;

    /// <summary>
    /// ctor
    /// </summary>
    public FederationReleaseRunner(
        FederationStore store,
        FederationSync sync,
        FederationOperations operations,
        FederationUpdateTransfer transfer,
        Func<ReleaseStore?> releases,
        ReleaseSyncState state,
        TimeProvider time,
        ILogger<FederationReleaseRunner> logger,
        ReleaseSyncConfiguration configuration,
        ReleaseLinkedSources linked,
        GitHubReleaseFeed github,
        ServerReleaseFeed servers,
        FederationChanges? changes = null)
    {
        this.store = store;
        this.sync = sync;
        this.operations = operations;
        this.transfer = transfer;
        this.releases = releases;
        this.state = state;
        this.time = time;
        this.logger = logger;
        this.configuration = configuration;
        this.linked = linked;
        this.github = github;
        this.servers = servers;
        this.changes = changes;
    }

    internal async Task<ReleaseSyncStatus> StatusAsync(CancellationToken ct)
    {
        var local = releases();
        var options = await configuration.ReadAsync(ct).ConfigureAwait(false);
        var peers = await linked.ListAsync(ct).ConfigureAwait(false);
        var names = peers.Where(peer => peer.Enabled && peer.Receive).Select(peer => new Uri(peer.Url).Authority).Distinct().ToArray();
        var items = state.Items(local, options, peers);
        var (last, cancelled) = state.Last(local);
        var available = local is not null;
        var linkedOnly = local?.LinkedOnly == true;
        var preset = configuration.Preset();
        var hasDownloadToken = local?.HasDownloadToken == true;
        return new ReleaseSyncStatus(options.Automatic, names, state.Running, last, options.Github,
            available, linkedOnly, preset, state.CanCancel, cancelled, hasDownloadToken)
        {
            Items = items,
        };
    }

    internal async Task<ReleaseSyncStatus?> SetAsync(bool automatic, CancellationToken ct)
    {
        var update = new ReleaseSyncSetting(automatic);
        var problem = await configuration.ChangeAsync(update, null, ct).ConfigureAwait(false);
        return problem is null ? await StatusAsync(ct).ConfigureAwait(false) : null;
    }

    internal async Task<bool> RunAsync(
        bool scheduled,
        CancellationToken request,
        string? target = null)
    {
        var local = releases();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(request);
        var ct = stop.Token;
        var started = local is not null && state.StartTransfer(stop);
        if (scheduled)
        {
            state.Dequeued();
        }

        if (!started || local is null)
        {
            return false;
        }

        try
        {
            var options = await configuration.ReadAsync(ct).ConfigureAwait(false);
            var now = time.GetUtcNow();
            if (scheduled && !options.Scheduled)
            {
                state.Schedule(now);
                return false;
            }

            var sources = options.Github.Where(source => source.Enabled
                && (target is null || source.Id == target)
                && (!scheduled || (source.Automatic ?? options.Automatic) && state.Due(source.Id, now))).ToArray();
            var active = await SourcesAsync(ct).ConfigureAwait(false);
            var peers = active.Where(peer => (target is null || peer.Peer.Id.ToString("N") == target)
                && (!scheduled || options.Auto(peer.Peer.Id))).ToArray();
            if (peers.Length == 0 && sources.Length == 0)
            {
                if (scheduled)
                {
                    state.Schedule(now);
                }

                return false;
            }

            var external = sources.Select(source => source.Id).ToArray();
            var linkedIds = peers.Select(peer => peer.Peer.Id.ToString("N"));
            state.Begin(local, external, linkedIds, now, ct);
            if (target is null)
            {
                state.Schedule(now);
            }

            var catalogs = await ReadCatalogsAsync(sources, ct).ConfigureAwait(false);
            var cutoff = time.GetUtcNow() - FederationWorker.Interval;
            foreach (var peer in peers)
            {
                var id = peer.Peer.Id;
                var key = id.ToString("N");
                var token = state.Token(key);
                if (token.IsCancellationRequested || scheduled && peer.LastAttemptAt >= cutoff)
                {
                    continue;
                }

                try
                {
                    await RefreshAsync(id, scheduled, cutoff, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex) when (token.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Release catalog refresh cancelled for {ServerId}", id);
                }
            }

            ct.ThrowIfCancellationRequested();
            var allowed = peers.Select(peer => peer.Peer.Id).ToHashSet();
            await SynchronizeAsync(local, options, catalogs, allowed, scheduled, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (stop.IsCancellationRequested && !request.IsCancellationRequested)
        {
            state.Report(local, null);
            logger.LogDebug(ex, "Release synchronization cancelled");
        }
        finally
        {
            state.FinishTransfer();
        }

        return true;
    }

    private async Task<ReleaseSourceCatalogs> ReadCatalogsAsync(
        GitHubReleaseSource[] sources,
        CancellationToken ct)
    {
        var offers = new List<FederationReleaseSource>();
        var failures = new List<string>();
        var owners = new Dictionary<Guid, string>();
        var errors = new Dictionary<string, (string Code, string? Channel)>();
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            var id = source.Id;
            var token = state.Token(id);
            if (token.IsCancellationRequested)
            {
                continue;
            }

            var server = source.Kind == "server";
            var repository = !server && GitHubReleaseSource.Normalize(source.Url) is { } url
                ? url["https://".Length..]
                : source.ToString();
            try
            {
                var catalog = server
                    ? await servers.ReadAsync(source, token).ConfigureAwait(false)
                    : await github.ReadAsync(source, token).ConfigureAwait(false);
                owners.Add(catalog.ServerId, id);
                offers.Add(catalog);
                var failed = server ? servers.FailedChannels(catalog.ServerId) : github.FailedChannels(catalog.ServerId);
                foreach (var channel in failed)
                {
                    var code = server ? servers.ChannelError(catalog.ServerId, channel) : github.ChannelError(catalog.ServerId, channel);
                    errors[id] = (code ?? "invalid", channel);
                    var failure = repository + ":" + channel;
                    failures.Add(failure);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or System.Text.Json.JsonException)
            {
                if (token.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Release catalog query cancelled for {Repository}", repository);
                    continue;
                }

                var code = FederationReleaseSync.ErrorCode(ex);
                var channel = source.Stable && source.Beta ? null : source.Stable ? "stable" : "beta";
                errors[id] = (code, channel);
                logger.LogWarning(ex, "Could not read the release catalog for {Repository}", repository);
                failures.Add(repository);
            }
        }

        return new ReleaseSourceCatalogs([.. offers], owners, errors, [.. failures]);
    }

    private async Task SynchronizeAsync(
        ReleaseStore local,
        ReleaseSyncOptions options,
        ReleaseSourceCatalogs catalogs,
        HashSet<Guid> allowed,
        bool scheduled,
        CancellationToken ct)
    {
        var reports = new Dictionary<string, FederationReleaseResult>();
        var result = await FederationReleaseSync.RunAsync(local, ReadAsync, DownloadAsync, logger, ct, Report).ConfigureAwait(false);
        var peers = await SourcesAsync(ct).ConfigureAwait(false);
        var current = peers.Where(peer => allowed.Contains(peer.Peer.Id)).ToArray();
        var now = time.GetUtcNow();
        foreach (var id in allowed)
        {
            var key = id.ToString("N");
            var peer = current.SingleOrDefault(entry => entry.Peer.Id == id);
            if (peer is null || peer.Error is not null || !sync.Answer(peer).Exchange.Catalogs.Any(item => item is { Role: "updates", Available: true }))
            {
                catalogs.Errors[key] = ("unavailable", null);
            }
        }

        foreach (var key in reports.Keys.Union(catalogs.Errors.Keys))
        {
            var (error, channel) = catalogs.Errors.GetValueOrDefault(key);
            var outcome = reports.GetValueOrDefault(key);
            state.Record(key, now, outcome, error, channel);
        }

        var errors = catalogs.Failures.ToList();
        if (catalogs.Offers.Length == 0 && current.Length > 0 && current.All(peer => peer.Error is not null))
        {
            var unavailable = current.Select(peer => new Uri(peer.Peer.HttpsAddress).Authority).Distinct();
            errors.AddRange(unavailable);
        }

        if (errors.Count != 0)
        {
            result = result with { Failed = result.Failed + errors.Count, FailedIds = [.. result.FailedIds, .. errors] };
        }

        state.Report(local, result);
        if (result.Downloaded > 0)
        {
            changes?.Publish("updates");
        }

        logger.LogInformation("Release synchronization finished with {Downloaded} downloads, {Skipped} skipped, {Conflicts} conflicts and {Failed} failures",
            result.Downloaded, result.Skipped, result.Conflicts, result.Failed);

        string Owner(Guid id) => catalogs.Owners.TryGetValue(id, out var key) ? key : id.ToString("N");

        void Report(Guid id, FederationReleaseResult outcome)
        {
            var key = Owner(id);
            reports[key] = outcome;
        }

        bool Included(Guid id)
        {
            var key = Owner(id);
            return !state.Token(key).IsCancellationRequested;
        }

        async Task<bool> IsCurrentAsync(CancellationToken token)
        {
            var currentOptions = await configuration.ReadAsync(token).ConfigureAwait(false);
            return ReferenceEquals(local, releases()) && (!scheduled || currentOptions.Scheduled && currentOptions.Automatic == options.Automatic)
                && options.Github.SequenceEqual(currentOptions.Github);
        }

        async Task<FederationReleaseSource[]> ReadAsync(CancellationToken token)
        {
            if (!await IsCurrentAsync(token).ConfigureAwait(false))
            {
                return [];
            }

            var offers = catalogs.Offers.Where(offer => Included(offer.ServerId));
            if (allowed.Count == 0)
            {
                return [.. offers];
            }

            var candidates = await SourcesAsync(token).ConfigureAwait(false);
            var sources = candidates.Where(peer => allowed.Contains(peer.Peer.Id) && Included(peer.Peer.Id));
            return [.. offers, .. sources.Select(peer => new FederationReleaseSource(peer.Peer.Id,
                sync.Answer(peer).Exchange.Catalogs.SingleOrDefault(item => item is { Role: "updates", Available: true })?.Items ?? []))];
        }

        async Task DownloadAsync(Guid peer, FederationCatalogItem item, Stream stream, CancellationToken token)
        {
            if (!await IsCurrentAsync(token).ConfigureAwait(false))
            {
                throw new IOException("The release source changed.");
            }

            var id = Owner(peer);
            token = state.Token(id);
            token.ThrowIfCancellationRequested();
            if (servers.Contains(peer))
            {
                await servers.DownloadAsync(peer, item, stream, token).ConfigureAwait(false);
                return;
            }

            if (catalogs.Offers.Any(source => source.ServerId == peer))
            {
                await github.DownloadAsync(peer, item, stream, token).ConfigureAwait(false);
                return;
            }

            if (!await transfer.DownloadAsync(peer, item, stream, token).ConfigureAwait(false))
            {
                throw new IOException("The source did not return the authorized release file.");
            }
        }
    }

    private async Task<FederationExchangeState[]> SourcesAsync(CancellationToken ct)
    {
        var peers = await store.ListExchangeAsync(ct).ConfigureAwait(false);
        return [.. peers.Where(peer => peer.Link.Enabled && peer.Credentials is not null
            && peer.Policy.Roles.Any(role => role.Role == "updates" && role.ReceiveCatalog)
            && FederationProtocol.Address(peer.Peer.HttpsAddress) is not null)];
    }

    private async Task RefreshAsync(Guid id, bool scheduled, DateTimeOffset cutoff, CancellationToken ct)
    {
        using var hold = await operations.HoldAsync(id, ct).ConfigureAwait(false);
        if (await store.FindExchangeAsync(id, ct).ConfigureAwait(false) is not { Credentials: { } link } peer
            || !peer.Policy.Roles.Any(role => role.Role == "updates" && role.ReceiveCatalog)
            || scheduled && peer.LastAttemptAt >= cutoff)
        {
            return;
        }

        try
        {
            await sync.RefreshAsync(peer, ct, scheduled).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Release catalog refresh failed for {ServerId}", id);
            await store.RecordExchangeAttemptAsync(id, link.LinkId, time.GetUtcNow(), "unavailable", ct,
                peer.Policy.Revision).ConfigureAwait(false);
        }
    }
}

internal sealed class FederationReleaseWorker(IServiceScopeFactory scopes, ReleaseSyncState state,
    ILogger<FederationReleaseWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (await state.WaitAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                var scope = scopes.CreateAsyncScope();
                await using (scope.ConfigureAwait(false))
                {
                    await scope.ServiceProvider.GetRequiredService<FederationReleaseRunner>()
                        .RunAsync(true, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                state.Dequeued();
                logger.LogWarning(ex, "Automatic release synchronization failed");
            }
        }
    }
}

internal static class FederationReleaseServices
{
    internal static void AddReleaseSynchronization(this IServiceCollection services,
        Func<IServiceProvider, Func<ReleaseStore?>> factory)
    {
        services.AddSingleton(factory);
        services.AddSingleton<ReleaseSyncState>();
        services.AddMemoryCache();
        services.AddDataProtection();
        services.AddHttpClient<GitHubReleaseFeed>(client => client.Timeout = TimeSpan.FromMinutes(2))
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(FeedHandler);
        services.AddHttpClient<ServerReleaseFeed>(client => client.Timeout = TimeSpan.FromMinutes(2))
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(FeedHandler);
        services.TryAddScoped<ClientUpdateStore>();
        services.AddScoped<ReleaseLinkedSources>();
        services.AddScoped<ReleaseSyncConfiguration>();
        services.AddScoped<FederationUpdateTransfer>();
        services.AddScoped<FederationReleaseRunner>();
        services.AddHostedService<FederationReleaseWorker>();
    }

    private static HttpClientHandler FeedHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
    };
}
