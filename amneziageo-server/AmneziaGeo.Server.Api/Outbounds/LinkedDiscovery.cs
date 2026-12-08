using AmneziaGeo.Server.Api.Rules;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Outbound;

namespace AmneziaGeo.Server.Api.Outbounds;

public sealed class LinkedDiscovery(OutboundStore store, LinkedHello hello, OutboundHost host, RouteApplier routes)
{
    public async Task<OutboundConfig> RefreshAsync(OutboundConfig held, CancellationToken ct)
    {
        if (held is not AwgOutboundConfig awg)
        {
            return held;
        }

        var observed = await hello.AskAsync(awg, ct).ConfigureAwait(false);
        using var hold = await host.HoldAsync(ct).ConfigureAwait(false);
        var saved = await store.DiscoverAsync(held, observed, ct).ConfigureAwait(false);
        var updated = await store.FindAsync(held.Id, ct).ConfigureAwait(false);
        if (saved && updated is not null && await host.FollowPathAsync(updated, ct).ConfigureAwait(false))
        {
            await routes.SettleAsync(ct).ConfigureAwait(false);
        }

        return updated ?? held;
    }
}

public sealed class LinkedDiscoveryWatch(IServiceScopeFactory scopes, TimeProvider time, ILogger<LinkedDiscoveryWatch> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var ticks = new PeriodicTimer(TimeSpan.FromSeconds(10), time);
        while (await ticks.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var services = scope.ServiceProvider;
                var settings = await services.GetRequiredService<SubscriptionStore>().ReadAsync(stoppingToken).ConfigureAwait(false);
                var store = services.GetRequiredService<OutboundStore>();
                var outbounds = await store.ListAsync(stoppingToken).ConfigureAwait(false);
                var refresher = services.GetRequiredService<LinkedDiscovery>();
                foreach (var outbound in outbounds.Where(one => one.IsEnabled && OutboundKind.IsAwg(one.Kind)))
                {
                    if (outbound.Discovery.CheckedUtc is { } checkedUtc
                        && time.GetUtcNow() - checkedUtc < TimeSpan.FromMinutes(settings.LinkedRefreshMinutes))
                    {
                        continue;
                    }

                    if (settings.LinkedRefreshMinutes > 0 || outbound.Discovery.CheckedUtc is null)
                    {
                        await refresher.RefreshAsync(outbound, stoppingToken).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Linked server refresh failed");
            }
        }
    }
}
