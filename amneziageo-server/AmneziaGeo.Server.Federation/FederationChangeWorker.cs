using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed class FederationChangeWorker(IServiceScopeFactory scopes, FederationOperations operations,
    FederationChanges changes, TimeProvider time, ILogger<FederationChangeWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (await changes.WaitAsync(stoppingToken).ConfigureAwait(false))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), time, stoppingToken).ConfigureAwait(false);
            try
            {
                await DispatchAsync(changes.Take(), stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not dispatch linked server changes");
            }
        }
    }

    internal async Task DispatchAsync(FederationChange[] batch, CancellationToken ct)
    {
        var ids = batch.Select(item => item.PeerId).ToHashSet();
        if (ids.Remove(Guid.Empty))
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var store = scope.ServiceProvider.GetRequiredService<FederationStore>();
                var peers = await store.ListExchangeAsync(ct).ConfigureAwait(false);
                ids.UnionWith(peers.Where(peer => peer.Credentials is not null && peer.Policy.Roles.Any(role =>
                    role.SendCatalog && batch.Any(item => item.PeerId == Guid.Empty && item.Role == role.Role)))
                    .Select(peer => peer.Peer.Id));
            }
        }

        var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct };
        await Parallel.ForEachAsync(ids, options, async (id, token) =>
        {
            try
            {
                await DispatchPeerAsync(id, batch, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not process changes for linked server {PeerId}", id);
            }
        }).ConfigureAwait(false);
    }

    private async Task DispatchPeerAsync(Guid id, FederationChange[] batch, CancellationToken ct)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            var store = services.GetRequiredService<FederationStore>();
            if (await store.FindExchangeAsync(id, ct).ConfigureAwait(false) is not { PolicyLinkId: { } link } peer)
            {
                return;
            }

            var requests = batch.Where(item => item.PeerId == Guid.Empty || item.PeerId == id && item.LinkId == link).ToArray();
            var outgoing = peer.Policy.Roles.Where(role => requests.Any(item => !item.Pull && item.Role == role.Role
                && (item.Withdraw || role.SendCatalog && peer.Credentials is not null))).Select(role => role.Role).ToArray();
            if (outgoing.Length > 0)
            {
                await services.GetRequiredService<FederationNotifications>().SendAsync(peer, outgoing, ct).ConfigureAwait(false);
            }

            if (!requests.Any(item => item.Pull))
            {
                return;
            }

            using var hold = await operations.HoldAsync(id, ct).ConfigureAwait(false);
            if (await store.FindExchangeAsync(id, ct).ConfigureAwait(false) is not { Policy.AutomaticRefresh: true } current
                || current.PolicyLinkId != link || !current.Policy.Roles.Any(role =>
                    role.ReceiveCatalog && requests.Any(item => item.Pull && item.Role == role.Role)))
            {
                return;
            }

            await services.GetRequiredService<FederationLinkCheck>().CheckAsync(id, ct, scheduled: true).ConfigureAwait(false);
            if (await store.FindExchangeAsync(id, ct).ConfigureAwait(false) is not { Credentials: { } credentials } active
                || credentials.LinkId != link || active.Link.Status is not ("online" or "unsupported"))
            {
                return;
            }

            await services.GetRequiredService<FederationSync>().RefreshAsync(active, ct, scheduled: true).ConfigureAwait(false);
            if (active.Policy.Roles.Any(role => role.Role == "updates" && role.ReceiveCatalog))
            {
                services.GetService<ReleaseSyncState>()?.Wake();
            }
        }
    }
}

internal static class FederationChangeServices
{
    internal static void AddFederationChanges(this IServiceCollection services)
    {
        services.AddSingleton<FederationChanges>();
        services.AddScoped<FederationNotifications>();
        services.AddSingleton<FederationChangeWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<FederationChangeWorker>());
    }
}
