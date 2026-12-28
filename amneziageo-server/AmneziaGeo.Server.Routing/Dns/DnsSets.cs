using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Routing.Dns;

/// <summary>
/// One address the resolver puts into the set of a rule.
/// </summary>
/// <param name="Rule">The rule the address belongs to.</param>
/// <param name="Address">The address itself.</param>
public sealed record DnsEntry(long Rule, IPAddress Address)
{
    /// <summary>
    /// Tells whether the address is an IPv6 one.
    /// </summary>
    public bool IsSix => Address.AddressFamily == AddressFamily.InterNetworkV6;
}

/// <summary>
/// One address a rule stands on until newer ones push it out.
/// </summary>
/// <param name="Rule">The rule the address belongs to.</param>
/// <param name="Address">The address itself.</param>
/// <param name="Seen">When the address was answered last.</param>
/// <param name="Until">The last confirmed expiry.</param>
public sealed record DnsStanding(long Rule, IPAddress Address, DateTimeOffset Seen, DateTimeOffset? Until = null);

/// <summary>
/// Puts the answered addresses into the sets of the rules, in batches.
/// </summary>
public sealed class DnsSets
{
    /// <summary>
    /// How many addresses go to the host in one command.
    /// </summary>
    public const int MaxBatch = 512;

    /// <summary>
    /// How often to remove expired addresses.
    /// </summary>
    public static readonly TimeSpan Sweep = TimeSpan.FromSeconds(5);

    private readonly ConcurrentQueue<DnsEntry> _waiting = new();

    private readonly ConcurrentDictionary<string, Held> _held = new(StringComparer.Ordinal);

    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly IHostNetwork _network;

    private readonly TimeProvider _time;

    private readonly int _standing;

    private readonly DnsStandIns? _standIns;

    private long _added;

    private long _stirs;

    private DateTimeOffset _swept;

    private bool _seeded;

    /// <summary>
    /// ctor
    /// </summary>
    public DnsSets(
        IHostNetwork network,
        TimeProvider? time = null,
        int standing = DnsDefaults.StandingAddresses,
        DnsStandIns? standIns = null)
    {
        _network = network;
        _time = time ?? TimeProvider.System;
        _standing = standing > 0 ? standing : 0;
        _standIns = standIns;
    }

    /// <summary>
    /// How many addresses wait to go to the host.
    /// </summary>
    public int Waiting => _waiting.Count;

    /// <summary>
    /// How many addresses went into the sets.
    /// </summary>
    public long Added => Interlocked.Read(ref _added);

    /// <summary>
    /// How many times the addresses the rules stand on changed.
    /// </summary>
    public long Stirs => Interlocked.Read(ref _stirs);

    /// <summary>
    /// Takes an address the resolver answered with, telling whether it has to go to the host.
    /// </summary>
    public bool Add(long rule, IPAddress address, TimeSpan lifetime, bool observed = false)
    {
        ArgumentNullException.ThrowIfNull(address);

        var now = _time.GetUtcNow();
        if (observed && _held.TryGetValue(Key(rule, address), out var held) && held.Until - now > lifetime / 2)
        {
            return false;
        }

        return Remember(new DnsEntry(rule, address), now, now + lifetime);
    }

    private bool Remember(DnsEntry entry, DateTimeOffset seen, DateTimeOffset until)
    {
        var key = Key(entry.Rule, entry.Address);
        var next = new Held(entry, until, seen);
        while (!_held.TryAdd(key, next))
        {
            if (!_held.TryGetValue(key, out var held))
            {
                continue;
            }

            if (held.Until >= until)
            {
                return false;
            }

            if (_held.TryUpdate(key, next, held))
            {
                break;
            }
        }

        Interlocked.Increment(ref _stirs);
        _waiting.Enqueue(entry);

        return true;
    }

    /// <summary>
    /// Tells whether an address sits in the set of a rule and its time has not run out.
    /// </summary>
    public bool Holds(long rule, IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        return _held.TryGetValue(Key(rule, address), out var held) && held.Until > _time.GetUtcNow();
    }

    /// <summary>
    /// Takes the addresses the rules stood on before the panel started.
    /// </summary>
    public void Restore(IReadOnlyList<DnsStanding> standings, TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(standings);

        var now = _time.GetUtcNow();
        foreach (var standing in standings)
        {
            if (standing.Until is not { } until || until <= now || standing.Seen > now)
            {
                continue;
            }

            var limit = standing.Seen + lifetime;
            if (limit > now)
            {
                Remember(new DnsEntry(standing.Rule, standing.Address), standing.Seen, until < limit ? until : limit);
            }
        }
    }

    /// <summary>
    /// Returns the addresses the rules of a plan stand on.
    /// </summary>
    public IReadOnlyList<DnsStanding> Standings(RoutePlan? plan) =>
        [.. Standing(Live(plan)).Values.Select(held => new DnsStanding(held.Entry.Rule, held.Entry.Address, held.Seen, held.Until))];

    /// <summary>
    /// Sends the addresses that wait into the sets of the rules the host carries.
    /// </summary>
    public async Task<int> FlushAsync(RoutePlan? plan, TimeSpan lifetime, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            if (now >= _swept)
            {
                _swept = now + Sweep;
                Expire(now);
            }

            var taken = _waiting.IsEmpty ? [] : Take(Live(plan), now, lifetime);
            foreach (var batch in taken.Chunk(MaxBatch))
            {
                await _network.FirewallAsync(Write(batch), ct).ConfigureAwait(false);
                Interlocked.Add(ref _added, batch.Length);
            }

            await StandAsync(plan, ct).ConfigureAwait(false);

            return taken.Count;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Puts a ruleset on the host together with the addresses whose time has not run out.
    /// </summary>
    public async Task<int> LayAsync(string ruleset, RoutePlan? plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ruleset);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_seeded)
            {
                Seed(await _network.ReadFirewallAsync(RouteRuleset.TableName, ct).ConfigureAwait(false));
                _seeded = true;
            }

            var kept = Kept(plan);
            var stood = plan is { StandIns: true } ? _standIns?.Lay() ?? string.Empty : string.Empty;
            try
            {
                await _network.FirewallAsync(ruleset + Write(kept) + stood, ct).ConfigureAwait(false);
            }
            catch
            {
                _standIns?.Spoil();
                throw;
            }

            if (plan is not { StandIns: true })
            {
                _standIns?.Forget();
            }

            return kept.Count;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Returns the commands that put the addresses into the sets.
    /// </summary>
    public static string Text(IReadOnlyList<DnsEntry> entries, TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var seconds = Seconds(lifetime);

        return Write([.. entries.Select(entry => (entry, seconds))]);
    }

    private static string Write(IReadOnlyList<(DnsEntry Entry, int Seconds)> items)
    {
        var text = new StringBuilder();
        foreach (var group in items.GroupBy(item => (item.Entry.Rule, item.Entry.IsSix)))
        {
            var elements = group
                .GroupBy(item => item.Entry.Address.ToString(), StringComparer.OrdinalIgnoreCase)
                .Select(same => $"{same.Key} timeout {same.Max(item => item.Seconds)}s");

            text.Append("add element inet ").Append(RouteRuleset.TableName).Append(' ');
            text.Append(RouteRuleset.NameSet(group.Key.Rule, group.Key.IsSix));
            text.Append(" { ").Append(string.Join(", ", elements)).Append(" }\n");
        }

        return text.ToString();
    }

    private static int Seconds(TimeSpan lifetime) => (int)Math.Max(1, Math.Ceiling(lifetime.TotalSeconds));

    // Carries to the host where the stand-in addresses lead, while it holds their map.
    private async Task StandAsync(RoutePlan? plan, CancellationToken ct)
    {
        if (_standIns is null || plan is not { StandIns: true })
        {
            return;
        }

        var text = _standIns.Changes();
        if (text.Length == 0)
        {
            return;
        }

        try
        {
            await _network.FirewallAsync(text, ct).ConfigureAwait(false);
        }
        catch
        {
            _standIns.Spoil();
            throw;
        }
    }

    private List<(DnsEntry Entry, int Seconds)> Take(HashSet<long> live, DateTimeOffset now, TimeSpan lifetime)
    {
        var taken = new Dictionary<DnsEntry, int>();
        var left = _waiting.Count;
        while (left-- > 0 && _waiting.TryDequeue(out var entry))
        {
            if (live.Contains(entry.Rule) && _held.TryGetValue(Key(entry.Rule, entry.Address), out var held)
                && held.Until > now)
            {
                taken[entry] = Math.Min(Seconds(lifetime), Seconds(held.Until - now));
            }
        }

        return [.. taken.Select(pair => (pair.Key, pair.Value))];
    }

    private static string Key(long rule, IPAddress address) =>
        rule.ToString(CultureInfo.InvariantCulture) + "|" + address;

    private List<(DnsEntry Entry, int Seconds)> Kept(RoutePlan? plan)
    {
        var now = _time.GetUtcNow();
        var live = Live(plan);
        Expire(now);

        return [.. _held.Values
            .Where(item => live.Contains(item.Entry.Rule) && item.Until > now)
            .Select(item => (item.Entry, Seconds(item.Until - now)))];
    }

    private void Expire(DateTimeOffset now)
    {
        foreach (var pair in _held)
        {
            if (pair.Value.Until <= now && _held.TryRemove(pair))
            {
                Interlocked.Increment(ref _stirs);
            }
        }
    }

    private Dictionary<string, Held> Standing(HashSet<long> live)
    {
        if (_standing == 0)
        {
            return [];
        }

        var now = _time.GetUtcNow();
        return _held
            .Where(pair => pair.Value.Until > now && live.Contains(pair.Value.Entry.Rule))
            .GroupBy(pair => pair.Value.Entry.Rule)
            .SelectMany(group => group.OrderByDescending(pair => pair.Value.Seen).Take(_standing))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
    }

    private void Seed(string json)
    {
        var now = _time.GetUtcNow();
        foreach (var laid in Read(json))
        {
            var until = now + laid.Left;
            var entry = new DnsEntry(laid.Rule, laid.Address);
            if (_held.TryAdd(Key(laid.Rule, laid.Address), new Held(entry, until, until - laid.Life)))
            {
                Interlocked.Increment(ref _stirs);
            }
        }
    }

    private static List<Laid> Read(string json)
    {
        if (json.Length == 0)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(json);

            return [.. document.RootElement.GetProperty("nftables").EnumerateArray().SelectMany(Elements)];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return [];
        }
    }

    private static IEnumerable<Laid> Elements(JsonElement item)
    {
        if (!item.TryGetProperty("set", out var set)
            || !set.TryGetProperty("name", out var name)
            || !set.TryGetProperty("elem", out var elements))
        {
            yield break;
        }

        if (RouteRuleset.NameSetRule(name.GetString() ?? string.Empty) is not { } rule)
        {
            yield break;
        }

        var life = Number(set, "timeout");
        foreach (var element in elements.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || !element.TryGetProperty("elem", out var inner)
                || !inner.TryGetProperty("val", out var value)
                || value.ValueKind != JsonValueKind.String
                || !IPAddress.TryParse(value.GetString(), out var address))
            {
                continue;
            }

            var left = Number(inner, "expires");
            var own = Number(inner, "timeout");
            if (left > 0)
            {
                yield return new Laid(rule, address, TimeSpan.FromSeconds(left), TimeSpan.FromSeconds(own > 0 ? own : life));
            }
        }
    }

    private static double Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;

    private static HashSet<long> Live(RoutePlan? plan) =>
        plan is null
            ? []
            : [.. plan.Legs.Where(leg => leg.IsOnHost && leg.Domains.Count > 0).Select(leg => leg.Rule.Id)];

    private sealed record Held(DnsEntry Entry, DateTimeOffset Until, DateTimeOffset Seen);

    private sealed record Laid(long Rule, IPAddress Address, TimeSpan Left, TimeSpan Life);
}
