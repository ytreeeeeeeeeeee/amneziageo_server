using AmneziaGeo.Server.Updates;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed class FederationWorker(IServiceScopeFactory scopes, FederationOperations operations, TimeProvider time,
    ILogger<FederationWorker> logger) : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), time);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await RefreshDueAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Federation refresh failed");
            }
        }
    }

    internal async Task RefreshDueAsync(CancellationToken ct)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var store = scope.ServiceProvider.GetRequiredService<FederationStore>();
            var sync = scope.ServiceProvider.GetRequiredService<FederationSync>();
            if (scope.ServiceProvider.GetService<FederationReplicaSync>() is { } replicas)
            {
                await replicas.PruneAsync(ct).ConfigureAwait(false);
            }

            var due = await store.DueExchangesAsync(time.GetUtcNow() - Interval, 16, ct).ConfigureAwait(false);
            var updates = false;
            foreach (var id in due)
            {
                using var hold = operations.TryHold(id);
                if (hold is null || await store.FindExchangeAsync(id, ct).ConfigureAwait(false)
                    is not { Credentials: not null, Policy.AutomaticRefresh: true } peer)
                {
                    continue;
                }

                try
                {
                    updates |= peer.Policy.Roles.Any(role => role.Role == "updates" && role.ReceiveCatalog);
                    await sync.RefreshAsync(peer, ct, scheduled: true).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Federation refresh failed for {ServerId}", id);
                    if (peer.Credentials is { } link)
                    {
                        await store.RecordExchangeAttemptAsync(id, link.LinkId, time.GetUtcNow(), "unavailable",
                            ct, peer.Policy.Revision).ConfigureAwait(false);
                    }
                }
            }

            var state = scope.ServiceProvider.GetService<ReleaseSyncState>();
            var now = time.GetUtcNow();
            if (state is not null && (updates || state.Due(now) && !state.Running
                && scope.ServiceProvider.GetService<Func<ReleaseStore?>>()?.Invoke() is not null))
            {
                state.Wake();
            }
        }
    }
}
