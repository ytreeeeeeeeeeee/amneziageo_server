using System.Net;
using System.Net.Sockets;
using AmneziaGeo.Server.Api.Diagnostics;
using AmneziaGeo.Server.Api.Firewall;
using AmneziaGeo.Server.Api.Rules;
using AmneziaGeo.Server.Core.Diagnostics;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Access;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Api.Dns;

/// <summary>
/// Runs the resolver and carries the answered addresses to the sets of the rules.
/// </summary>
public sealed class DnsHost : BackgroundService
{
    private static readonly TimeSpan Between = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan Saving = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan StandSaving = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan Doors = TimeSpan.FromMinutes(1);

    private const int WarmPerTick = 16;

    private readonly SemaphoreSlim _turn = new(1, 1);

    private readonly IServiceScopeFactory _scopes;

    private readonly RoutePlans _plans;

    private readonly DnsSets _sets;

    private readonly DnsState _state;

    private readonly DnsFailureReport _failures;

    private readonly AccessNames _names;

    private readonly StandInBook _book;

    private readonly DnsHolders _holders;

    private readonly DnsStandIns _standIns;

    private readonly TimeProvider _time;

    private readonly ILogger<DnsHost> _logger;

    private readonly PanelJournal? _journal;

    private DnsServer? _server;

    private DnsRoutes? _routes;

    private readonly SemaphoreSlim _checkGate = new(1, 1);

    private Task _checking = Task.CompletedTask;

    private int _refreshDoors;

    private readonly SemaphoreSlim _poke = new(0, 1);

    private readonly Dictionary<DnsWarmName, DnsWarmTry> _asked = new();
    private DnsRoutes? _warmingRoutes;
    private RoutePlan? _warmingPlan;
    private IReadOnlyList<DnsWarmName> _warmNames = [];

    private DnsSettings _settings = DnsDefaults.Settings;

    private long _saved;

    private long _stood;

    private DateTimeOffset _saving;

    private DateTimeOffset _standSaving;

    private DateTimeOffset _warmAt = DateTimeOffset.MaxValue;

    private DateTimeOffset _doorsAt;

    private bool _restored;

    private int _holdersDue;

    /// <summary>
    /// ctor
    /// </summary>
    public DnsHost(
        IServiceScopeFactory scopes,
        RoutePlans plans,
        DnsSets sets,
        DnsState state,
        AccessNames names,
        StandInBook book,
        DnsHolders holders,
        DnsStandIns standIns,
        TimeProvider time,
        ILogger<DnsHost> logger,
        PanelJournal? journal = null)
    {
        _scopes = scopes;
        _plans = plans;
        _sets = sets;
        _state = state;
        _failures = new DnsFailureReport(() => _plans.Held, time, LogFailure);
        _state.Observe(_failures);
        _names = names;
        _book = book;
        _holders = holders;
        _standIns = standIns;
        _time = time;
        _logger = logger;
        _journal = journal;
        _plans.Kept += Poke;
        _book.Stirred += RefreshHolders;
        _holders.Stirred += Poke;
    }

    /// <summary>
    /// The settings the resolver runs with.
    /// </summary>
    public DnsSettings Settings => _settings;

    /// <summary>
    /// Returns the addresses a name answers with through its DNS policy.
    /// </summary>
    public async Task<IReadOnlyList<IPAddress>?> AskAsync(
        string name,
        CancellationToken ct,
        IPAddress? client = null,
        string? inbound = null)
    {
        if (_routes is { } routes)
        {
            return await routes.CheckClientAsync(name, client, inbound, ct).ConfigureAwait(false);
        }

        return [];
    }

    /// <summary>
    /// Takes the settings anew and starts the resolver over.
    /// </summary>
    public Task RestartAsync(CancellationToken ct) => StartAsync(true, ct);

    /// <summary>
    /// Starts the resolver over on the addresses of the configurations with the settings it runs with.
    /// </summary>
    public Task RebindAsync(CancellationToken ct) => StartAsync(false, ct);

    /// <inheritdoc/>
    public override async Task StopAsync(CancellationToken ct)
    {
        _server?.Stop();
        _server = null;
        Hush();
        _state.Stopped();
        await base.StopAsync(ct).ConfigureAwait(false);
        try
        {
            await _checking.WaitAsync(ct).ConfigureAwait(false);
            await SaveStandInsAsync(true, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Lets the plan go and the gates with it.
    /// </summary>
    public override void Dispose()
    {
        _plans.Kept -= Poke;
        _book.Stirred -= RefreshHolders;
        _holders.Stirred -= Poke;
        _checkGate.Dispose();
        _poke.Dispose();
        _turn.Dispose();
        base.Dispose();
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        try
        {
            await RestartAsync(stopping).ConfigureAwait(false);
            while (!stopping.IsCancellationRequested)
            {
                await RestAsync(stopping).ConfigureAwait(false);
                await BookAsync(stopping).ConfigureAwait(false);
                await MindAsync(stopping).ConfigureAwait(false);
                CheckApplied(stopping);
                await WarmAsync(stopping).ConfigureAwait(false);
                await FlushAsync(stopping).ConfigureAwait(false);
                await SaveAsync(stopping).ConfigureAwait(false);
                await SaveStandInsAsync(false, stopping).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    internal async Task RecheckAsync(bool manual, CancellationToken ct)
    {
        Interlocked.Exchange(ref _refreshDoors, 1);
        Poke();
        await _checkGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_routes is { } routes && _plans.Held is { } plan)
            {
                await routes.CheckAppliedAsync(plan, ct, retryFailures: true, force: manual).ConfigureAwait(false);
            }
        }
        finally
        {
            _checkGate.Release();
        }
    }

    private void CheckApplied(CancellationToken ct)
    {
        if (_checking.IsCompleted && _routes is { } routes && _plans.Held is { } plan)
        {
            _checking = CheckAppliedAsync(routes, plan, ct);
        }
    }

    private async Task CheckAppliedAsync(DnsRoutes routes, RoutePlan plan, CancellationToken ct)
    {
        try
        {
            await _checkGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (ReferenceEquals(_routes, routes) && ReferenceEquals(_plans.Held, plan))
                {
                    await routes.CheckAppliedAsync(plan, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                _checkGate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "the applied DNS routes were not checked");
        }
        finally
        {
            if (!ReferenceEquals(plan, _plans.Held))
            {
                Poke();
            }
        }
    }

    private async Task StartAsync(bool anew, CancellationToken ct)
    {
        await _turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _server?.Stop();
            _server = null;
            Hush();
            using var scope = _scopes.CreateScope();
            _settings = anew || _state.Chosen is null
                ? await scope.ServiceProvider.GetRequiredService<DnsStore>().ReadAsync(ct).ConfigureAwait(false)
                : _state.Chosen;
            await _book.RefreshAsync(scope.ServiceProvider, ct).ConfigureAwait(false);
            await _holders.RefreshAsync(scope.ServiceProvider, ct).ConfigureAwait(false);
            var plan = _plans.Held
                ?? await scope.ServiceProvider.GetRequiredService<RouteApplier>().BuildAsync(ct).ConfigureAwait(false);
            var needed = DnsNeed.Of(plan, _book.Holds);
            var holders = _holders.Count;
            var picked = _holders.Picked;
            var kept = DnsNeed.Kept(needed, holders, picked);
            _state.Need(needed);
            _state.Hold(holders);
            _state.Pick(picked);
            _state.Took(_settings, DnsNeed.Running(_settings, kept));
            if (!_settings.IsEnabled || !kept)
            {
                _state.Stopped();
                return;
            }

            await RestoreAsync(scope.ServiceProvider, ct).ConfigureAwait(false);
            var addresses = await AddressesAsync(scope.ServiceProvider, _settings, ct).ConfigureAwait(false);
            if (addresses.Count == 0)
            {
                _state.Stopped("there is no address to answer the clients on");
                return;
            }

            Serve(addresses);
        }
        finally
        {
            _turn.Release();
            Poke();
        }
    }

    private void Serve(IReadOnlyList<IPAddress> addresses)
    {
        var routes = new DnsRoutes(() => _plans.Held, failures: _failures);
        var resolver = new DnsResolver(
            routes,
            new DnsCache(_settings.CacheSize, _time),
            _sets,
            () => _plans.Held,
            _settings,
            _state,
            LandAsync,
            _names.Hear,
            _standIns,
            _book.For,
            routes);

        var server = new DnsServer(resolver);
        var taken = default(IReadOnlyList<IPAddress>);
        try
        {
            taken = server.Start(addresses, _settings.Port);
        }
        catch (SocketException ex)
        {
            routes.Dispose();
            _state.Stopped(ex.Message);
            _logger.LogWarning(ex, "the resolver did not take the addresses of the tunnels");
            return;
        }

        _server = server;
        _routes = routes;
        _state.Started([.. taken.Select(address => address.ToString())], _time.GetUtcNow());
        _logger.LogInformation(
            "the resolver answers on {Addresses} port {Port}",
            string.Join(", ", _state.Listening),
            _settings.Port);
    }

    // Lets the name servers go, with the connections kept to them.
    private void Hush()
    {
        _routes?.Dispose();
        _routes = null;
    }

    // Rests until the soonest work of the resolver falls due, or the plan or an answer wakes it; a stopped resolver
    // rests as long as the sets of the rules let it.
    private async Task RestAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var warmed = ReferenceEquals(_routes, _warmingRoutes) && ReferenceEquals(_plans.Held, _warmingPlan);
        var next = warmed ? _warmAt : now;
        var rest = _routes is null
            ? Rest(_settings.NameLifetime)
            : DnsPace.Rest(now, next, _saving, now + DnsSets.Sweep);
        await Task.Delay(DnsPace.Least, _time, ct).ConfigureAwait(false);
        await _poke.WaitAsync(rest - DnsPace.Least, ct).ConfigureAwait(false);
    }

    // Wakes the resolver before its rest runs out.
    private void Poke()
    {
        try
        {
            _poke.Release();
        }
        catch (Exception ex) when (ex is SemaphoreFullException or ObjectDisposedException)
        {
        }
    }

    // Starts the resolver when the routing comes to need it or a client picks it or holds a file that names it and stops
    // it when none is left, and lays the rules and the firewall anew when that or the interfaces the firewall keeps from
    // the resolver changed.
    private async Task MindAsync(CancellationToken ct)
    {
        if (_plans.Held is not { } plan || _state.Chosen is null)
        {
            return;
        }

        try
        {
            var needed = DnsNeed.Of(plan, _book.Holds);
            var holders = _holders.Count;
            var picked = _holders.Picked;
            var kept = DnsNeed.Kept(needed, holders, picked);
            var turned = kept != DnsNeed.Kept(_state.Needed, _state.Holders, _state.Picked);
            var spare = _settings.IsEnabled && kept && !needed && (turned || _state.Needed);
            if (turned)
            {
                await StartAsync(false, ct).ConfigureAwait(false);
                if (_settings.IsEnabled && needed)
                {
                    _logger.LogInformation("the routing needs the resolver: it answers the clients");
                }
                else if (_settings.IsEnabled && !kept)
                {
                    _logger.LogInformation(
                        "the routing does not need the resolver any more, and no client picks it or holds a file that names it: it stopped");
                }
            }
            else if (needed != _state.Needed || holders != _state.Holders || picked != _state.Picked)
            {
                _state.Need(needed);
                _state.Hold(holders);
                _state.Pick(picked);
            }

            if (spare)
            {
                _logger.LogInformation(
                    "the routing does not need the resolver: it answers the clients that pick it ({Picked}) and whose files name it ({Holders})",
                    picked,
                    holders);
            }

            using var scope = _scopes.CreateScope();
            var running = _state.Settings ?? _settings with { IsEnabled = false };
            var lagging = turned || plan.Dns.IsEnabled != running.IsEnabled;
            if (lagging)
            {
                await scope.ServiceProvider.GetRequiredService<FirewallApplier>().SettleAsync(ct).ConfigureAwait(false);
            }

            var refresh = Interlocked.Exchange(ref _refreshDoors, 0) != 0;
            var shut = await KeptOutAsync(scope.ServiceProvider, running, lagging || refresh, ct).ConfigureAwait(false);
            var moved = !shut.SequenceEqual(_state.KeptOut, StringComparer.Ordinal);
            if (moved)
            {
                _state.Shut(shut);
                if (shut.Count > 0)
                {
                    _logger.LogWarning(
                        "the firewall keeps the clients of {Interfaces} from the resolver: they keep their own name servers and the rules by name miss them",
                        string.Join(", ", shut));
                }
            }

            if (lagging || moved || !plan.Unanswered.SequenceEqual(_state.KeptOut, StringComparer.Ordinal))
            {
                await scope.ServiceProvider.GetRequiredService<RouteApplier>().SettleAsync(ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "the resolver did not follow what the routing needs");
        }
    }

    // Returns the interfaces the firewall keeps from the running resolver, read at most once a minute unless asked fresh.
    private async Task<IReadOnlyList<string>> KeptOutAsync(
        IServiceProvider services,
        DnsSettings running,
        bool fresh,
        CancellationToken ct)
    {
        if (!running.IsEnabled)
        {
            return [];
        }

        var now = _time.GetUtcNow();
        if (!fresh && now < _doorsAt)
        {
            return _state.KeptOut;
        }

        _doorsAt = now + Doors;
        var configs = await services.GetRequiredService<ConfigStore>().ListAsync(ct).ConfigureAwait(false);

        return await services.GetRequiredService<ResolverDoors>().KeptOutAsync(running, configs, ct, fresh).ConfigureAwait(false);
    }

    private void RefreshHolders()
    {
        Interlocked.Exchange(ref _holdersDue, 1);
        Poke();
    }

    private async Task BookAsync(CancellationToken ct)
    {
        var holdersDue = Interlocked.Exchange(ref _holdersDue, 0) != 0;
        var bookDue = _book.Due;
        if (!bookDue && !holdersDue)
        {
            return;
        }

        try
        {
            using var scope = _scopes.CreateScope();
            if (bookDue)
            {
                await _book.RefreshAsync(scope.ServiceProvider, ct).ConfigureAwait(false);
            }

            await _holders.RefreshAsync(scope.ServiceProvider, ct).ConfigureAwait(false);
            _standIns.Sweep();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "the clients the stand-in addresses go by were not read");
        }
    }

    // Carries what an answer brought to the sets and has the resolver look at its way out.
    private async Task LandAsync(CancellationToken ct)
    {
        await FlushAsync(ct).ConfigureAwait(false);
        Poke();
    }

    // Returns a quarter of the life of an address, from half a second to a minute.
    private static TimeSpan Rest(TimeSpan lifetime) =>
        TimeSpan.FromTicks(Math.Clamp(lifetime.Ticks / 4, Between.Ticks, Saving.Ticks));

    private bool LogFailure(DnsRouteFailure failure)
    {
        var level = failure.Severity == "error" ? LogLevel.Error : LogLevel.Warning;
        if (_journal is not null && !_journal.Accepts(level))
        {
            return false;
        }

        var message = FailureMessage(failure);
        if (_journal is not null)
        {
            if (message.Length > JournalDefaults.LongestMessage)
            {
                message = message[..JournalDefaults.LongestMessage];
            }

            return _journal.Keep(new JournalEntry(_time.GetUtcNow(), level.ToString(), nameof(DnsHost), message, string.Empty,
                failure.JournalReference), level);
        }

        _logger.Log(level, "{Failure}", message);
        return false;
    }

    internal static string FailureMessage(DnsRouteFailure failure)
    {
        var name = failure.Source.Name;
        var (source, section, field) = failure.Source.Kind switch
        {
            "outbound" => ($"linked server '{name}'", $"Routing > Linked servers > '{name}'", "Server DNS"),
            "balancer" => ($"balancer '{name}'", $"Routing > Balancers > '{name}'", "Balancer DNS"),
            "entry" => ($"routing rule '{name}'", $"Routing > '{name}'", "DNS for domains"),
            "rule" => ($"address set '{name}'", $"Routing > Addresses > '{name}'", "DNS addresses"),
            _ => ("the system DNS of this server", "System DNS settings on this server", string.Empty),
        };
        var setting = failure.Code switch
        {
            "outbound-off" or "balancer-off" => "Enabled",
            "outbound-down" => "Connections",
            "no-member" or "no-live-member" => "Linked servers",
            "unknown-outbound" => "Route",
            _ => field,
        };
        var location = setting.Length > 0 ? $"{section} > {setting}" : section;
        var path = failure.Outbound is { } outbound && outbound != name ? $" via '{outbound}'" : string.Empty;
        var detail = failure.Detail.Trim().TrimEnd('.');
        var reason = detail.Length > 0 ? $" {char.ToUpperInvariant(detail[0])}{detail[1..]}." : string.Empty;
        var missing = failure.Servers.Where(server => !detail.Contains(server, StringComparison.Ordinal)).ToArray();
        var servers = missing.Length > 0 ? $" Configured DNS {string.Join(", ", missing)}." : string.Empty;

        return $"DNS failed for {source}{path}.{reason} Check {location}.{servers}";
    }

    private async Task WarmAsync(CancellationToken ct)
    {
        if (_routes is not { } routes)
        {
            return;
        }

        var asking = _time.GetUtcNow();
        var plan = _plans.Held;
        var planChanged = !ReferenceEquals(plan, _warmingPlan);
        if (planChanged)
        {
            _warmNames = DnsWarm.Names(plan);
            _warmingPlan = plan;
        }

        if (planChanged || !ReferenceEquals(routes, _warmingRoutes))
        {
            _asked.Clear();
            _warmingRoutes = routes;
            _warmAt = _warmNames.Count == 0 ? DateTimeOffset.MaxValue : asking;
        }

        if (_warmAt > asking)
        {
            return;
        }

        var lifetime = _settings.NameLifetime;
        var wanted = _warmNames
            .Where(one => !_asked.TryGetValue(one, out var last) || last.Again <= asking)
            .OrderBy(one => _asked.TryGetValue(one, out var last) ? last.Again : DateTimeOffset.MinValue)
            .Take(WarmPerTick)
            .ToArray();

        if (wanted.Length == 0)
        {
            _warmAt = WarmAt(_warmNames, asking);

            return;
        }

        var found = await DnsWarm.AskAsync(routes, wanted, ct, routes.ForRule, _time).ConfigureAwait(false);
        if (!ReferenceEquals(routes, _routes) || !ReferenceEquals(plan, _plans.Held))
        {
            return;
        }

        var now = _time.GetUtcNow();
        var answered = new Dictionary<DnsWarmName, TimeSpan>();
        foreach (var item in found)
        {
            var left = item.Received.AddSeconds(_settings.Limit(item.Ttl)) - now;
            if (left <= TimeSpan.Zero)
            {
                continue;
            }

            _sets.Add(item.Name.Rule, item.Address, left);
            if (!answered.TryGetValue(item.Name, out var previous) || left < previous)
            {
                answered[item.Name] = left;
            }
        }

        foreach (var one in wanted)
        {
            _asked[one] = answered.TryGetValue(one, out var remaining)
                ? new DnsWarmTry(now + DnsWarm.Rest(remaining), 0)
                : Missed(one, now, lifetime);
        }

        _warmAt = WarmAt(_warmNames, now);
    }

    // Returns when the next name falls due to be asked, now for a name never asked.
    private DateTimeOffset WarmAt(IReadOnlyList<DnsWarmName> names, DateTimeOffset now)
    {
        var at = DateTimeOffset.MaxValue;
        foreach (var name in names)
        {
            var again = _asked.TryGetValue(name, out var last) ? last.Again : now;
            if (again < at)
            {
                at = again;
            }
        }

        return at;
    }

    private DnsWarmTry Missed(DnsWarmName name, DateTimeOffset now, TimeSpan lifetime)
    {
        var misses = (_asked.TryGetValue(name, out var last) ? last.Misses : 0) + 1;

        return new DnsWarmTry(now + DnsWarm.Again(misses, lifetime), misses);
    }

    private async Task FlushAsync(CancellationToken ct)
    {
        try
        {
            await _sets.FlushAsync(_plans.Held, _settings.NameLifetime, ct).ConfigureAwait(false);
        }
        catch (HostNetworkException ex)
        {
            _logger.LogWarning(ex, "the answered addresses did not reach the sets of the rules");
        }
    }

    private async Task RestoreAsync(IServiceProvider services, CancellationToken ct)
    {
        if (_restored)
        {
            return;
        }

        _restored = true;
        var stood = await services.GetRequiredService<StandInStore>().ListAsync(ct).ConfigureAwait(false);
        if (stood.Count > 0)
        {
            _standIns.Restore(stood);
            _stood = _standIns.Stirs;
            _logger.LogInformation("{Count} stand-in addresses came back", stood.Count);
        }

        var standings = await services.GetRequiredService<DnsStandingStore>().ListAsync(ct).ConfigureAwait(false);
        if (standings.Count == 0)
        {
            return;
        }

        _sets.Restore(standings, _settings.NameLifetime);
        _logger.LogInformation("{Count} addresses the rules stand on came back", standings.Count);
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (now < _saving)
        {
            return;
        }

        _saving = now + Saving;
        var stirs = _sets.Stirs;
        if (stirs == _saved || _plans.Held is null)
        {
            return;
        }

        try
        {
            using var scope = _scopes.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<DnsStandingStore>();
            await store.SaveAsync(_sets.Standings(_plans.Held), ct).ConfigureAwait(false);
            _saved = stirs;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "the addresses the rules stand on did not reach the panel database");
        }
    }

    // Saves the stand-in addresses once they changed, at most every few seconds unless the panel stops.
    private async Task SaveStandInsAsync(bool now, CancellationToken ct)
    {
        var stirs = _standIns.Stirs;
        var at = _time.GetUtcNow();
        if (stirs == _stood || (!now && at < _standSaving))
        {
            return;
        }

        _standSaving = at + StandSaving;
        try
        {
            using var scope = _scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<StandInStore>().SaveAsync(_standIns.Held(), ct).ConfigureAwait(false);
            _stood = stirs;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "the stand-in addresses did not reach the panel database");
        }
    }

    private static async Task<IReadOnlyList<IPAddress>> AddressesAsync(
        IServiceProvider services,
        DnsSettings settings,
        CancellationToken ct)
    {
        if (settings.Listen.Count > 0)
        {
            return [.. settings.Listen.Select(one => DnsRules.Address(one, out var address) ? address : null).OfType<IPAddress>()];
        }

        var configs = await services.GetRequiredService<ConfigStore>().ListAsync(ct).ConfigureAwait(false);

        return
        [
            .. configs
                .SelectMany(config => config.Address)
                .Select(Bare)
                .OfType<IPAddress>()
                .Distinct()
        ];
    }

    private static IPAddress? Bare(string range)
    {
        var slash = range.IndexOf('/', StringComparison.Ordinal);
        var text = slash < 0 ? range : range[..slash];

        return IPAddress.TryParse(text.Trim(), out var address) ? address : null;
    }

    /// <summary>
    /// When a name is asked about again and how many times it missed.
    /// </summary>
    private sealed record DnsWarmTry(DateTimeOffset Again, int Misses);
}
