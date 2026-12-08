using AmneziaGeo.Server.Awg.Netlink;
using System.Net.Sockets;
using AmneziaGeo.Server.Api.Configs;
using AmneziaGeo.Server.Api.Rules;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Outbound;
using AmneziaGeo.Server.Routing.Probe;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Api.Outbounds;

/// <summary>
/// Probes the outbounds that are due one and lays the rules again when a verdict changes; the same round lays again
/// the interfaces and the rules of the outbounds and the interfaces of the endpoints the host lost, looking at the host
/// when the kernel told of a change.
/// </summary>
public sealed class ProbeWatch : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ProbeRunner _runner;
    private readonly ProbeLive _live;
    private readonly OutboundHost _host;
    private readonly BalanceLive _carrying;
    private readonly ConfigWatch _endpoints;
    private readonly DatabaseVersion _version;
    private readonly HostChanges _changes;
    private readonly TimeProvider _time;
    private readonly ILogger<ProbeWatch> _logger;
    private readonly Dictionary<string, DateTimeOffset> _resting = new(StringComparer.Ordinal);
    private IReadOnlyList<OutboundConfig> _outbounds = [];
    private long? _seen;
    private DateTimeOffset? _rulesAgain;
    private DateTimeOffset? _retireAgain;
    private bool _firewallPending;

    /// <summary>
    /// ctor
    /// </summary>
    public ProbeWatch(
        IServiceScopeFactory scopes,
        ProbeRunner runner,
        ProbeLive live,
        OutboundHost host,
        BalanceLive carrying,
        ConfigWatch endpoints,
        DatabaseVersion version,
        HostChanges changes,
        TimeProvider time,
        ILogger<ProbeWatch> logger)
    {
        _scopes = scopes;
        _runner = runner;
        _live = live;
        _host = host;
        _carrying = carrying;
        _endpoints = endpoints;
        _version = version;
        _changes = changes;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Probes every outbound that is due one.
    /// </summary>
    public async Task LookAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var services = scope.ServiceProvider;
            var changed = _changes.Take();
            await _endpoints.LookAsync(services, changed, ct).ConfigureAwait(false);
            var (outbounds, moved) = await KeepAsync(services, changed, ct).ConfigureAwait(false);
            var due = outbounds.Where(_runner.IsDue).ToArray();
            foreach (var outbound in due)
            {
                moved |= await _runner.RunAsync(outbound, ct).ConfigureAwait(false);
            }

            var routes = services.GetRequiredService<RouteApplier>();
            if (!moved && !SelectionChanged(services, outbounds, changed || due.Length > 0))
            {
                await routes.RetryAsync(ct).ConfigureAwait(false);
                return;
            }

            _carrying.Keep(_host.Carrying(outbounds));
            await routes.SettleAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            _logger.LogWarning(ex, "the outbounds were not probed");
        }
    }

    private bool SelectionChanged(IServiceProvider services, IReadOnlyList<OutboundConfig> outbounds, bool rechecked)
    {
        var plan = services.GetRequiredService<RoutePlans>().Held;
        if (plan is null)
        {
            return false;
        }

        var watched = plan.Ways.Balancers.Where(one => one.IsEnabled &&
            (one.Strategy == BalanceStrategy.Best
                || rechecked && !one.Members.Any(name => plan.Ways.IsAlive(name) && plan.Ways.Outbound(name) is { IsEnabled: true }))).ToArray();
        var linked = rechecked
            ? plan.Legs.Where(leg => leg.IsOnHost && leg.Rule.Action == RouteAction.Out)
                .Select(leg => leg.Rule.Outbound.Trim()).Distinct(StringComparer.Ordinal)
                .Select(plan.Ways.Outbound).OfType<OutboundConfig>()
                .Where(one => one.IsEnabled && OutboundKind.IsAwg(one.Kind)).ToArray()
            : [];
        if (watched.Length == 0 && linked.Length == 0)
        {
            return false;
        }

        var states = _host.States(outbounds);
        var next = plan.Ways with
        {
            Latencies = RouteApplier.Latencies(states),
            Alive = states.Where(one => one.Carries).Select(one => one.Name).ToHashSet(StringComparer.Ordinal),
            Paths = RouteApplier.Paths(_host, outbounds, states),
        };
        return linked.Any(one => plan.Ways.CanUse(one) != next.CanUse(one))
            || watched.Any(one => !Selected(plan.Ways, one, AddressFamily.InterNetwork)
                    .SequenceEqual(Selected(next, one, AddressFamily.InterNetwork), StringComparer.Ordinal)
                || !Selected(plan.Ways, one, AddressFamily.InterNetworkV6)
                    .SequenceEqual(Selected(next, one, AddressFamily.InterNetworkV6), StringComparer.Ordinal));
    }

    private static IEnumerable<string> Selected(RouteWays ways, Balancer balancer, AddressFamily family)
    {
        var (_, candidates) = ways.Members(balancer, family);
        return candidates.Length > 0 && !BalanceStrategy.Spreads(balancer.Strategy)
            ? [ways.Preferred(balancer, candidates).Name]
            : candidates.Select(one => one.Name);
    }

    // Reads the outbounds when the database changed and, when the host or the outbounds changed or something the host
    // refused is due to be tried again, lays again what the host lost of them while a change of the outbounds waits.
    private async Task<(IReadOnlyList<OutboundConfig> Outbounds, bool Moved)> KeepAsync(
        IServiceProvider services,
        bool changed,
        CancellationToken ct)
    {
        using var hold = await _host.HoldAsync(ct).ConfigureAwait(false);
        var version = _version.Read();
        var fresh = version is null || version != _seen;
        var carrying = fresh ? _host.Carrying(_outbounds) : null;
        var settingsChanged = false;
        if (fresh)
        {
            var reloaded = await services.GetRequiredService<OutboundStore>().ListAsync(ct).ConfigureAwait(false);
            settingsChanged = !_outbounds.Select(outbound => (outbound.Id, outbound.Mark, outbound.UpdatedUtc))
                .SequenceEqual(reloaded.Select(outbound => (outbound.Id, outbound.Mark, outbound.UpdatedUtc)));
            _outbounds = reloaded;
            _seen = version;
        }

        var outbounds = _outbounds;
        var moved = _live.Sync(outbounds);
        var now = _time.GetUtcNow();
        if (fresh)
        {
            Forget(outbounds);
        }

        carrying ??= _host.Carrying(outbounds);
        if (fresh || !(_retireAgain > now))
        {
            try
            {
                moved |= await _host.RetireMissingAsync(outbounds, ct).ConfigureAwait(false);
                _retireAgain = null;
            }
            catch (Exception ex) when (ex is HostNetworkException or SocketException)
            {
                _retireAgain = now + ConfigWatch.Retry;
                _logger.LogWarning(ex, "the resources of removed outbounds could not be released");
            }
        }

        foreach (var outbound in outbounds)
        {
            try
            {
                moved |= await _host.TryAlternateAddressAsync(outbound, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HostNetworkException or NetlinkException or SocketException)
            {
                _logger.LogWarning(ex, "the alternate address of '{Outbound}' could not be installed", outbound.Name);
            }
        }

        if (changed || fresh || _rulesAgain <= now || _resting.Values.Any(again => again <= now))
        {
            moved |= await MendAsync(outbounds, fresh, now, ct).ConfigureAwait(false);
        }
        _firewallPending |= moved || settingsChanged;
        if (fresh || !(_rulesAgain > now))
        {
            moved |= await KeepRulesAsync(outbounds, now, ct).ConfigureAwait(false);
        }

        moved |= !carrying.ToHashSet(StringComparer.Ordinal).SetEquals(_host.Carrying(outbounds));
        return (outbounds, moved);
    }

    // Lets go of the waits of the outbounds that are gone.
    private void Forget(IReadOnlyList<OutboundConfig> outbounds)
    {
        foreach (var gone in _resting.Keys.Where(name => outbounds.All(one => one.Name != name)).ToArray())
        {
            _resting.Remove(gone);
        }
    }

    // Restores outbound resources, retrying a refused operation within the wait only when the outbounds changed.
    private async Task<bool> MendAsync(IReadOnlyList<OutboundConfig> outbounds, bool fresh, DateTimeOffset now,
        CancellationToken ct)
    {
        var mended = false;
        foreach (var outbound in outbounds)
        {
            if (!fresh && _resting.TryGetValue(outbound.Name, out var again) && again > now)
            {
                continue;
            }

            try
            {
                var laid = await _host.MendAsync(outbound, ct).ConfigureAwait(false);
                _resting.Remove(outbound.Name);
                if (!laid)
                {
                    continue;
                }

                mended = true;
                _logger.LogWarning("the network resources of '{Outbound}' were restored", outbound.Name);
            }
            catch (Exception ex) when (ex is HostNetworkException or SocketException)
            {
                _resting[outbound.Name] = now + ConfigWatch.Retry;
                _logger.LogWarning(ex, "the network resources of '{Outbound}' could not be restored", outbound.Name);
            }
        }

        return mended;
    }

    // Lays again the rules of the outbounds the host lost.
    private async Task<bool> KeepRulesAsync(IReadOnlyList<OutboundConfig> outbounds, DateTimeOffset now, CancellationToken ct)
    {
        var recoveringFirewall = _host.FirewallPending;
        try
        {
            if (await _host.KeepSealAsync(ct).ConfigureAwait(false))
            {
                _logger.LogWarning("the rule that refuses marked packets no outbound takes was gone and is laid again");
            }

            foreach (var outbound in outbounds)
            {
                if (await _host.KeepRuleAsync(outbound, ct).ConfigureAwait(false))
                {
                    _logger.LogWarning("the policy rule of '{Outbound}' was missing or differed and is applied again",
                        outbound.Name);
                }
            }

            if (_firewallPending || recoveringFirewall)
            {
                await _host.FirewallAsync(outbounds, ct).ConfigureAwait(false);
                _firewallPending = false;
            }

            _rulesAgain = null;
            if (recoveringFirewall)
            {
                _logger.LogInformation("the outbound firewall was restored after a failed application");
            }

            return recoveringFirewall;
        }
        catch (Exception ex) when (ex is HostNetworkException or SocketException)
        {
            _rulesAgain = now + ConfigWatch.Retry;
            _logger.LogWarning(ex, "the routing rules or firewall of the outbounds were not applied again");
            return false;
        }
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await LookAsync(stopping).ConfigureAwait(false);
                await _changes.WaitAsync(ProbeDefaults.Tick, stopping).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
