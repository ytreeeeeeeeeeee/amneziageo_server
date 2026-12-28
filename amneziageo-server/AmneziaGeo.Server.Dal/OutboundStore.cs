using System.Net;
using System.Text.Json;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Proxy;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Routing.Outbound;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// What managing an outbound produced.
/// </summary>
public enum OutboundOutcome
{
    Ok = 0,
    Invalid = 1,
    NameTaken = 2,
    Unknown = 3,
    NoMark = 4,
    AddressTaken = 5,
}

/// <summary>
/// The outbound a command produced, and why it was refused.
/// </summary>
public sealed record OutboundResult(OutboundOutcome Outcome, string Code, string Message, OutboundConfig? Record, TunnelAddressConflict? AddressConflict = null)
{
    /// <summary>
    /// Tells whether the command went through.
    /// </summary>
    public bool IsOk => Outcome == OutboundOutcome.Ok;

    /// <summary>
    /// Returns the outbound a command produced.
    /// </summary>
    public static OutboundResult Done(OutboundConfig outbound) =>
        new(OutboundOutcome.Ok, string.Empty, string.Empty, outbound);

    /// <summary>
    /// Returns a refusal with the reason behind it.
    /// </summary>
    public static OutboundResult No(OutboundOutcome outcome, string code, string message) =>
        new(outcome, code, message, null);
}

/// <summary>
/// Adds, changes and removes the outbounds the panel holds.
/// </summary>
public sealed class OutboundStore
{
    private readonly IReadOnlyList<IOutboundEntityFactory> _factories;
    private static readonly JsonSerializerOptions DiscoveryJson = new(JsonSerializerDefaults.Web);

    private readonly AppDbContext _db;
    private readonly TimeProvider _time;

    /// <summary>
    /// ctor
    /// </summary>
    public OutboundStore(AppDbContext db, IEnumerable<IOutboundEntityFactory> factories, TimeProvider? time = null)
    {
        _db = db;
        _factories = [.. factories];
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Returns every outbound the panel holds, in the order they are read in.
    /// </summary>
    public async Task<IReadOnlyList<OutboundConfig>> ListAsync(CancellationToken ct)
    {
        var found = await _db.Outbounds
            .AsNoTracking()
            .OrderBy(outbound => outbound.Position)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var outbounds = await new LinkedPaths(_db).ResolveAsync([.. found.Select(one => one.ToConfig())], ct).ConfigureAwait(false);
        if (outbounds.All(one => one.ProxyId is null))
        {
            return outbounds;
        }

        var proxies = new TransportProxyStore(_db);
        var ids = outbounds.Select(one => one.ProxyId).OfType<long>().Distinct().ToArray();
        var held = await _db.TransportProxies.AsNoTracking().Where(one => ids.Contains(one.Id)).ToListAsync(ct).ConfigureAwait(false);
        var targets = await proxies.TargetsAsync(held, ct).ConfigureAwait(false);
        var byId = held.ToDictionary(one => one.Id);
        return [.. outbounds.Select(one => one.ProxyId is { } proxyId && byId.TryGetValue(proxyId, out var proxy)
            ? one with { ProxyLink = Link(one, proxy, targets[proxyId]) }
            : one)];
    }

    /// <summary>
    /// Returns one outbound, or null when the panel holds none under the number.
    /// </summary>
    public async Task<OutboundConfig?> FindAsync(long id, CancellationToken ct)
    {
        var found = await _db.Outbounds
            .AsNoTracking()
            .FirstOrDefaultAsync(outbound => outbound.Id == id, ct)
            .ConfigureAwait(false);

        return found is null ? null : await ResolveAsync(found.ToConfig(), ct).ConfigureAwait(false);
    }

    public async Task<bool> DiscoverAsync(OutboundConfig held, OutboundDiscovery observed, CancellationToken ct)
    {
        var before = DiscoveryText(held.Discovery);
        var after = DiscoveryText(observed);
        var changed = await _db.Outbounds.Where(one => one.Id == held.Id && one.UpdatedUtc == held.UpdatedUtc
            && one.DiscoveryJson == before).ExecuteUpdateAsync(set => set.SetProperty(one => one.DiscoveryJson, after), ct).ConfigureAwait(false);
        return changed == 1;
    }

    internal static string DiscoveryText(OutboundDiscovery discovery) => discovery is
        { Service: { Port: 0, ServerName.Length: 0, Pin.Length: 0 }, Active: null, CheckedUtc: null, Fault.Length: 0, Offers.Count: 0 }
        ? string.Empty : JsonSerializer.Serialize(discovery, DiscoveryJson);

    internal static OutboundDiscovery ReadDiscovery(string text) =>
        text.Length == 0 ? new() : JsonSerializer.Deserialize<OutboundDiscovery>(text, DiscoveryJson) ?? new();

    /// <summary>
    /// Adds the outbound that leaves through the uplink of the host, once, to a fresh database.
    /// </summary>
    public Task SeedAsync(CancellationToken ct) => _db.AloneAsync(() => AddDirectAsync(ct), ct);

    // Adds the outbound through the uplink of the host when the database holds no outbound.
    private async Task AddDirectAsync(CancellationToken ct)
    {
        if (await _db.Outbounds.AnyAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        var now = _time.GetUtcNow();
        var entity = Create(LocalOutboundDefaults.Direct());
        entity.CreatedUtc = now;
        entity.UpdatedUtc = now;
        _db.Outbounds.Add(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds an outbound, giving it the first free mark and the place at the end.
    /// </summary>
    public Task<OutboundResult> AddAsync(OutboundConfig draft, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (await TakenAsync(draft.Name, 0, ct).ConfigureAwait(false))
        {
            return Taken(draft.Name);
        }

        var mark = await FreeMarkAsync(ct).ConfigureAwait(false);
        if (mark == 0)
        {
            return OutboundResult.No(OutboundOutcome.NoMark, "no-mark", "the panel holds as many outbounds as it can");
        }

        var full = draft with
        {
            Mark = mark,
            Table = OutboundRules.TableOf(mark, draft.UsesInterface),
            Position = await NextPositionAsync(ct).ConfigureAwait(false),
        };

        full = await ResolveAsync(full, ct).ConfigureAwait(false);
        var fault = OutboundRules.Check(full) ?? await CheckConnectionAsync(full, ct).ConfigureAwait(false);
        if (fault is not null)
        {
            return Refused(fault);
        }

        if (await InterfaceFaultAsync(full, null, ct).ConfigureAwait(false) is { } occupied)
        {
            return OutboundResult.No(OutboundOutcome.NameTaken, occupied.Code, occupied.Message);
        }

        if (await TunnelAddressConflicts.OutboundAsync(_db, full, null, ct).ConfigureAwait(false) is { } conflict)
        {
            return Conflict(conflict);
        }

        var now = _time.GetUtcNow();
        var entity = Create(full);
        entity.CreatedUtc = now;
        entity.UpdatedUtc = now;
        _db.Outbounds.Add(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        return OutboundResult.Done(await ResolveAsync(entity.ToConfig(), ct).ConfigureAwait(false));
    }, ct);

    /// <summary>
    /// Replaces the settings of an outbound, keeping its mark and its place and carrying a new name into what names it.
    /// </summary>
    public Task<OutboundResult> ChangeAsync(long id, OutboundConfig draft, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(draft);
        var entity = await _db.Outbounds.FirstOrDefaultAsync(outbound => outbound.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        if (await TakenAsync(draft.Name, id, ct).ConfigureAwait(false))
        {
            return Taken(draft.Name);
        }

        var mark = (uint)entity.Mark;
        var full = await ResolveAsync(draft with
        {
            Id = id, ParentId = entity.ParentId, Mark = mark, Position = entity.Position, Table = OutboundRules.TableOf(mark, draft.UsesInterface),
        }, ct).ConfigureAwait(false);
        var fault = OutboundRules.Check(full) ?? await CheckConnectionAsync(full, ct).ConfigureAwait(false);
        if (fault is not null)
        {
            return Refused(fault);
        }

        if (await InterfaceFaultAsync(full, entity.ToConfig(), ct).ConfigureAwait(false) is { } occupied)
        {
            return OutboundResult.No(OutboundOutcome.NameTaken, occupied.Code, occupied.Message);
        }

        if (await TunnelAddressConflicts.OutboundAsync(_db, full, entity.ToConfig(), ct).ConfigureAwait(false) is { } conflict)
        {
            return Conflict(conflict);
        }

        var old = entity.Name;
        var now = RevisionAfter(entity.UpdatedUtc);
        var replacement = Create(full);
        if (entity.GetType() != replacement.GetType())
        {
            replacement.Id = entity.Id;
            replacement.CreatedUtc = entity.CreatedUtc;
            _db.Outbounds.Remove(entity);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            entity = replacement;
            _db.Outbounds.Add(entity);
        }
        else
        {
            entity.Update(full);
        }

        entity.UpdatedUtc = now;
        await NameFollow.WayAsync(_db, old, entity.Name, now, ct).ConfigureAwait(false);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        return OutboundResult.Done(await ResolveAsync(entity.ToConfig(), ct).ConfigureAwait(false));
    }, ct);

    /// <summary>
    /// Turns an outbound on or off.
    /// </summary>
    public Task<OutboundResult> SwitchAsync(long id, bool on, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        var entity = await _db.Outbounds.FirstOrDefaultAsync(outbound => outbound.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        var held = entity.ToConfig();
        if (await TunnelAddressConflicts.OutboundAsync(_db, held with { IsEnabled = on }, held, ct).ConfigureAwait(false) is { } conflict)
        {
            return Conflict(conflict);
        }

        entity.IsEnabled = on;
        entity.UpdatedUtc = RevisionAfter(entity.UpdatedUtc);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return OutboundResult.Done(await ResolveAsync(entity.ToConfig(), ct).ConfigureAwait(false));
    }, ct);

    /// <summary>
    /// Removes an unused linked server.
    /// </summary>
    public Task<OutboundResult> RemoveAsync(long id, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        var entity = await _db.Outbounds.FirstOrDefaultAsync(outbound => outbound.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        if (await _db.Outbounds.AnyAsync(one => one.ParentId == id, ct).ConfigureAwait(false))
        {
            return OutboundResult.No(OutboundOutcome.Invalid, "outbound-has-connections", "the linked server has additional connections");
        }

        if (await UserAsync(entity.Name, ct).ConfigureAwait(false) is { } user)
        {
            return OutboundResult.No(OutboundOutcome.Invalid, "outbound-in-use", user);
        }

        var gone = entity.ToConfig();
        _db.Outbounds.Remove(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        return OutboundResult.Done(gone);
    }, ct);

    /// <summary>
    /// Swaps an outbound with the one above or below it.
    /// </summary>
    public Task<OutboundResult> MoveAsync(long id, bool up, CancellationToken ct, long? targetId = null) => _db.AloneAsync(async () =>
    {
        var all = await _db.Outbounds
            .Where(one => targetId == null || one.Kind != OutboundKind.Local && one.ParentId == null)
            .OrderBy(one => one.Position).ThenBy(one => one.Id).ToListAsync(ct).ConfigureAwait(false);
        var index = all.FindIndex(one => one.Id == id);
        if (index < 0)
        {
            return Missing(id);
        }

        var outbound = all[index];
        var target = targetId.HasValue ? all.FindIndex(one => one.Id == targetId.Value) : index + (up ? -1 : 1);
        if (targetId.HasValue && target < 0)
        {
            return Missing(targetId.Value);
        }

        var next = targetId.HasValue ? RowOrder.Destination(index, target, up) : target;
        if (next >= 0 && next < all.Count && next != index)
        {
            RowOrder.Place(all, index, next, one => one.Position, (one, position) => one.Position = position);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return OutboundResult.Done(await ResolveAsync(outbound.ToConfig(), ct).ConfigureAwait(false));
    }, ct);

    private async Task<OutboundConfig> ResolveAsync(OutboundConfig outbound, CancellationToken ct)
    {
        outbound = (await new LinkedPaths(_db).ResolveAsync([outbound], ct).ConfigureAwait(false))[0];
        if (outbound.ProxyId is not { } id)
        {
            return outbound;
        }

        var catalog = new TransportProxyStore(_db);
        var proxy = await catalog.FindAsync(id, ct).ConfigureAwait(false);
        var link = proxy is null ? null : Link(outbound, proxy, await catalog.TargetsAsync(proxy, ct).ConfigureAwait(false));
        return outbound with { ProxyLink = link };
    }

    private static OutboundProxyLink? Link(OutboundConfig outbound, TransportProxyEntity proxy, ProxyTargets? targets)
    {
        if (outbound is not AwgOutboundConfig awg || !TransportProxyStore.AllowsOutbound(proxy, targets, awg.Host, awg.Port)
            || (!proxy.AllowAnonymous && outbound.ProxyToken.Length == 0)
            || !ProxyTargetRules.TryHost(proxy.Host, out var host))
        {
            return null;
        }

        var endpoint = new UriBuilder("wss", host, proxy.Port, proxy.Path.Trim('/'));
        return new OutboundProxyLink(endpoint.Uri.AbsoluteUri, proxy.ServerName, proxy.Pin);
    }

    private async Task<OutboundFault?> CheckConnectionAsync(OutboundConfig outbound, CancellationToken ct)
    {
        var root = outbound.ParentId ?? outbound.Id;
        if (outbound.ParentId is { } parent && !await _db.Outbounds.AnyAsync(
            one => one.Id == parent && one.ParentId == null && (one.Kind == OutboundKind.Wg || one.Kind == OutboundKind.Ws), ct).ConfigureAwait(false))
        {
            return new OutboundFault("unknown-linked-server", "the linked server does not exist");
        }

        if (root <= 0)
        {
            return null;
        }

        var others = await _db.Outbounds.AsNoTracking()
            .Where(one => one.Id != outbound.Id && (one.Id == root || one.ParentId == root))
            .ToListAsync(ct).ConfigureAwait(false);
        if (others.Count == 0)
        {
            return null;
        }

        if (outbound is not AwgOutboundConfig awg)
        {
            return new OutboundFault("bad-outbound-connection", "a linked server with connections requires a tunnel");
        }

        var peer = Curve25519.PublicOf(awg.PrivateKey);
        var addresses = awg.Address.Select(InterfaceAddress).ToHashSet();
        if (others.Select(one => one.ToConfig()).OfType<AwgOutboundConfig>()
            .Any(one => one.PublicKey == peer || one.Address.Select(InterfaceAddress).Any(addresses.Contains)))
        {
            return new OutboundFault("outbound-peer-in-use", "connections to a linked server require distinct peer keys and addresses");
        }

        return null;
    }

    private static IPAddress? InterfaceAddress(string range) =>
        IPAddress.TryParse(range.Split('/')[0].Trim(), out var address) ? address : null;

    private static OutboundResult Conflict(TunnelAddressConflict conflict) =>
        new(OutboundOutcome.AddressTaken, TunnelAddressConflict.Error, conflict.Describe(), null, conflict);

    private static OutboundResult Refused(OutboundFault fault) =>
        OutboundResult.No(OutboundOutcome.Invalid, fault.Code, fault.Message);

    private async Task<string?> UserAsync(string name, CancellationToken ct)
    {
        if (await _db.Rules.AnyAsync(rule => rule.Outbound == name, ct).ConfigureAwait(false))
        {
            return $"a rule leaves through the outbound '{name}'";
        }

        var balancers = await _db.Balancers.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var balancer = balancers.FirstOrDefault(one => NameFollow.Names(one.Members, name, StringComparer.Ordinal));
        if (balancer is not null)
        {
            return $"the balancer '{balancer.Name}' picks from the outbound '{name}'";
        }

        return null;
    }

    private async Task<bool> TakenAsync(string name, long id, CancellationToken ct)
    {
        var body = name.Trim();
        if (await _db.Outbounds.AnyAsync(one => one.Name == body && one.Id != id, ct).ConfigureAwait(false))
        {
            return true;
        }

        if (await _db.Balancers.AnyAsync(one => one.Name == body, ct).ConfigureAwait(false))
        {
            return true;
        }
        var unchanged = id > 0 && await _db.Outbounds.AnyAsync(one => one.Id == id && one.Name == body, ct).ConfigureAwait(false);
        return !unchanged && await _db.Configs.AnyAsync(one => one.Name == body, ct).ConfigureAwait(false);
    }

    private async Task<OutboundFault?> InterfaceFaultAsync(OutboundConfig candidate, OutboundConfig? previous,
        CancellationToken ct)
    {
        if (!candidate.UsesInterface)
        {
            return null;
        }

        if (previous is not null && previous.InterfaceName == candidate.InterfaceName
            && previous.OwnsInterface != candidate.OwnsInterface)
        {
            return new("interface-ownership-change",
                "choose another interface when switching between a managed and an existing-interface outbound");
        }

        var id = previous?.Id ?? 0;
        var rows = await _db.Outbounds.AsNoTracking().Where(one => one.Id != id).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(one => one.ToConfig()).Any(one => one.InterfaceName == candidate.InterfaceName
            && (one.OwnsInterface || candidate.OwnsInterface))
            ? new("interface-in-use", $"the interface '{candidate.InterfaceName}' is reserved by another outbound")
            : null;
    }

    private async Task<uint> FreeMarkAsync(CancellationToken ct)
    {
        var taken = await _db.Outbounds.Select(outbound => outbound.Mark).ToListAsync(ct).ConfigureAwait(false);
        for (var mark = OutboundRules.FirstMark; mark <= OutboundRules.LastMark; mark++)
        {
            if (!taken.Contains(mark))
            {
                return mark;
            }
        }

        return 0;
    }

    private async Task<int> NextPositionAsync(CancellationToken ct)
    {
        var last = await _db.Outbounds.MaxAsync(outbound => (int?)outbound.Position, ct).ConfigureAwait(false);
        return (last ?? 0) + 1;
    }

    private static OutboundResult Missing(long id) =>
        OutboundResult.No(OutboundOutcome.Unknown, "unknown-outbound", $"there is no outbound under the number {id}");

    // Probe results use this timestamp as the saved revision, including when the clock stalls or moves back.
    private DateTimeOffset RevisionAfter(DateTimeOffset previous)
    {
        var now = _time.GetUtcNow();
        return now > previous ? now : previous.AddTicks(1);
    }

    private static OutboundResult Taken(string name) =>
        OutboundResult.No(
            OutboundOutcome.NameTaken,
            "name-taken",
            $"the panel already carries an outbound called '{name}'");

    private OutboundEntity Create(OutboundConfig config)
    {
        var entity = _factories
                         .Select(factory => factory.Create(config))
                         .FirstOrDefault(one => one is not null)
                     ?? throw new InvalidOperationException($"no persistence is registered for '{config.Kind}'");
        entity.Update(config);
        return entity;
    }
}
