using System.Text.Json;
using System.Net;
using AmneziaGeo.Server.Routing.Route;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// What managing a routing rule produced.
/// </summary>
public enum RouteOutcome
{
    Ok = 0,
    Invalid = 1,
    NameTaken = 2,
    Unknown = 3,
}

/// <summary>
/// The rule a command produced, and why it was refused.
/// </summary>
public sealed record RouteResult(RouteOutcome Outcome, string Code, string Message, RouteRule? Record)
{
    /// <summary>
    /// Tells whether the command went through.
    /// </summary>
    public bool IsOk => Outcome == RouteOutcome.Ok;

    /// <summary>
    /// Returns the rule a command produced.
    /// </summary>
    public static RouteResult Done(RouteRule rule) => new(RouteOutcome.Ok, string.Empty, string.Empty, rule);

    /// <summary>
    /// Returns a refusal with the reason behind it.
    /// </summary>
    public static RouteResult No(RouteOutcome outcome, string code, string message) =>
        new(outcome, code, message, null);
}

/// <summary>
/// Changes the handler of a routing rule.
/// </summary>
public sealed record RouteLink(long Id, string FromAction, string FromOutbound, string Action, string Outbound);

/// <summary>
/// The list of a rule a client or an endpoint is named in.
/// </summary>
public enum RuleSide
{
    Clients = 0,
    Inbounds = 1,
}

/// <summary>
/// Reads the names a rule matches by on one side.
/// </summary>
public static class RuleSides
{
    /// <summary>
    /// Returns the names on the side of a rule.
    /// </summary>
    public static IReadOnlyList<string> Of(this RouteRule rule, RuleSide side)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return side == RuleSide.Clients ? rule.Clients : rule.Inbounds;
    }

    /// <summary>
    /// Returns how the names of a side are told apart: clients whatever the case, endpoints exactly.
    /// </summary>
    public static StringComparer Comparer(this RuleSide side) =>
        side == RuleSide.Clients ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// Returns the rules that name the client or the endpoint, by number.
    /// </summary>
    public static IReadOnlyList<long> Naming(IEnumerable<RouteRule> rules, RuleSide side, string name) =>
        [.. rules.Where(rule => rule.Of(side).Contains(name, side.Comparer())).Select(rule => rule.Id)];
}

/// <summary>
/// Adds, changes and removes the routing rules the panel holds.
/// </summary>
public sealed class RouteStore
{
    private static readonly char[] Breaks = [',', ' ', '\t', '\n', '\r'];

    private readonly AppDbContext _db;

    private readonly TimeProvider _time;

    /// <summary>
    /// ctor
    /// </summary>
    public RouteStore(AppDbContext db, TimeProvider? time = null)
    {
        _db = db;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Returns every rule the panel holds, in the order they are read in.
    /// </summary>
    public async Task<IReadOnlyList<RouteRule>> ListAsync(CancellationToken ct)
    {
        var found = await _db.Rules
            .Include(rule => rule.Matches).ThenInclude(match => match.Rule)
            .AsNoTracking()
            .Where(rule => rule.Id > 0)
            .OrderBy(rule => rule.Position).ThenBy(rule => rule.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return [.. found.Select(Read)];
    }

    /// <summary>
    /// Returns the complete rule order.
    /// </summary>
    public async Task<IReadOnlyList<RouteRule>> TableAsync(CancellationToken ct)
    {
        var found = await _db.Rules.Include(rule => rule.Matches).ThenInclude(match => match.Rule).AsNoTracking().OrderBy(rule => rule.Position).ThenBy(rule => rule.Id).ToListAsync(ct).ConfigureAwait(false);

        return [.. found.Select(Read)];
    }

    /// <summary>
    /// Adds the bundled route for local networks.
    /// </summary>
    public Task SeedLocalAsync(CancellationToken ct) => _db.AloneAsync(async () =>
    {
        if (await _db.Seeds.AnyAsync(one => one.Name == RouteDefaults.LocalKey, ct).ConfigureAwait(false))
        {
            return;
        }

        var rows = await TableAsync(ct).ConfigureAwait(false);
        var missing = MissingLocalNetworks(rows.Where(one => one.IsEnabled));
        var now = _time.GetUtcNow();
        if (missing.Length > 0 && !rows.Any(one => one.Criteria is [{ DefaultKey: RouteDefaults.LocalKey }]
            || one.IsDefault && one.Action == RouteAction.Block))
        {
            await AddDefaultRowAsync(LocalDefault(rows), missing, RouteDefaults.LocalKey, ct).ConfigureAwait(false);
        }

        _db.Seeds.Add(new SeedEntity { Name = RouteDefaults.LocalKey, Version = 1, UpdatedUtc = now });
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
    }, ct);

    public Task AddDefaultsAsync(CancellationToken ct) => _db.AloneAsync(async () =>
    {
        var rows = await TableAsync(ct).ConfigureAwait(false);
        var missing = MissingLocalNetworks(rows.Where(one => one.IsEnabled || one.Action == RouteAction.Direct));
        if (missing.Length > 0)
        {
            var hasLocal = await _db.TrafficRules.AnyAsync(one => one.DefaultKey == RouteDefaults.LocalKey, ct).ConfigureAwait(false);
            await AddDefaultRowAsync(LocalDefault(rows), missing, hasLocal ? null : RouteDefaults.LocalKey, ct).ConfigureAwait(false);
        }

        if (!rows.Any(IsGlobalTorrentBlock))
        {
            await AddTorrentDefaultAsync(rows, ct).ConfigureAwait(false);
        }
    }, ct);

    public Task ResetDefaultsAsync(CancellationToken ct) => _db.AloneAsync(async () =>
    {
        await _db.Rules.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await _db.TrafficRules.Where(one => one.DefaultKey == RouteDefaults.FallbackKey
                || one.DefaultKey == RouteDefaults.LocalKey || one.DefaultKey == RouteDefaults.TorrentKey)
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await AddDefaultRowAsync(LocalDefault([]), RouteDefaults.LocalNetworks, RouteDefaults.LocalKey, ct).ConfigureAwait(false);
        await AddTorrentDefaultAsync([], ct).ConfigureAwait(false);
        var fallback = RouteDefaults.Fresh(RouteDefaults.FallbackName) with { Action = RouteAction.Direct, Position = int.MaxValue };
        await AddDefaultRowAsync(fallback, [], RouteDefaults.FallbackKey, ct).ConfigureAwait(false);
    }, ct);

    private static bool IsGlobalTorrentBlock(RouteRule rule) =>
        rule.Action == RouteAction.Block && rule.Protocol == RouteProtocol.BitTorrent && !rule.HasTargets
        && rule.Clients.Count == 0 && rule.Inbounds.Count == 0 && rule.Ports.Count == 0 && rule.SourcePorts.Count == 0;

    private static RouteRule LocalDefault(IReadOnlyList<RouteRule> rows) =>
        RouteDefaults.Fresh(ProfileName(RouteDefaults.LocalName, rows.Select(one => one.Name))) with { Action = RouteAction.Direct };

    private async Task AddTorrentDefaultAsync(IReadOnlyList<RouteRule> rows, CancellationToken ct)
    {
        var name = ProfileName(RouteDefaults.TorrentName, rows.Select(one => one.Name));
        var draft = RouteDefaults.Fresh(name) with
        {
            Action = RouteAction.Block,
            Protocol = RouteProtocol.BitTorrent,
        };
        await _db.TrafficRules.Where(one => one.DefaultKey == RouteDefaults.TorrentKey
                && !_db.RoutingEntryRules.Any(link => link.RuleId == one.Id))
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        var named = await _db.TrafficRules.AnyAsync(one => one.DefaultKey == RouteDefaults.TorrentKey, ct).ConfigureAwait(false);
        await AddDefaultRowAsync(draft, [], named ? null : RouteDefaults.TorrentKey, ct).ConfigureAwait(false);
    }

    private static string[] MissingLocalNetworks(IEnumerable<RouteRule> rows)
    {
        var covered = rows.Where(one => !one.IsDefault && !Scoped(one))
            .SelectMany(one => one.Targets)
            .Select(raw => RouteRules.Target(raw))
            .Where(target => target?.Kind == AmneziaGeo.Server.Geo.GeoRuleKind.Cidr)
            .Select(target => IPNetwork.TryParse(target!.Value, out var range) ? (IPNetwork?)range : null)
            .OfType<IPNetwork>().ToArray();
        return [.. RouteDefaults.LocalNetworks.Where(text =>
        {
            var range = IPNetwork.Parse(text);
            return !covered.Any(one => one.BaseAddress.AddressFamily == range.BaseAddress.AddressFamily
                && one.PrefixLength <= range.PrefixLength && one.Contains(range.BaseAddress));
        })];
    }

    private async Task AddDefaultRowAsync(RouteRule draft, IReadOnlyList<string> targets, string? key, CancellationToken ct)
    {
        var position = draft.Position == int.MaxValue ? draft.Position : await NextPositionAsync(ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var entity = new RoutingEntryEntity { CreatedUtc = now, UpdatedUtc = now };
        var dns = draft.Protocol == RouteProtocol.BitTorrent ? TrafficDnsMode.Skip : TrafficDnsMode.Default;
        var criterion = new TrafficRule { Name = draft.Name, Targets = targets, DnsMode = dns };
        await WriteInlineAsync(entity, WithInline(draft with { Position = position }, criterion), ct).ConfigureAwait(false);
        entity.Matches.Single().Rule.DefaultKey = key;
        _db.Rules.Add(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Resets a bundled routing rule.
    /// </summary>
    public Task<RouteResult> ResetAsync(long id, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        var held = await FindAsync(id, ct).ConfigureAwait(false);
        if (held is null)
        {
            return Missing(id);
        }

        if (!held.IsBundled)
        {
            return RouteResult.No(RouteOutcome.Invalid, "bad-default-route", "the route has no bundled settings");
        }

        var draft = RouteDefaults.Fresh(held.Name) with { Action = RouteAction.Direct };
        var criterion = new TrafficRule
        {
            Name = held.Name,
            Targets = held.IsDefault ? [] : RouteDefaults.LocalNetworks,
            DnsMode = TrafficDnsMode.Default,
        };
        return await ChangeCoreAsync(id, draft, ct, criterion).ConfigureAwait(false);
    }, ct);

    public Task<IReadOnlyList<TrafficRule>> ListCriteriaAsync(CancellationToken ct) => new TrafficRuleStore(_db, _time).ListAsync(ct);

    public async Task<TrafficRuleResult> ImportCriterionAsync(TrafficRule draft, CancellationToken ct)
    {
        var store = new TrafficRuleStore(_db, _time);
        var held = await _db.TrafficRules.AsNoTracking().FirstOrDefaultAsync(rule => rule.Name == draft.Name, ct).ConfigureAwait(false);
        return held is null
            ? await store.AddAsync(draft, ct).ConfigureAwait(false)
            : await store.ChangeAsync(held.Id, draft, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Imports a legacy exception.
    /// </summary>
    public Task<RouteResult> ImportExceptionAsync(RouteRule draft, CancellationToken ct) =>
        _db.AloneAsync(async () =>
        {
            if (!RouteBasic.Holds(draft.Id))
            {
                return Missing(draft.Id);
            }

            var held = await _db.Rules.Include(rule => rule.Matches).ThenInclude(match => match.Rule).FirstOrDefaultAsync(rule => rule.Id == draft.Id, ct).ConfigureAwait(false);
            if (held is not null)
            {
                return await ChangeCoreAsync(draft.Id, draft, ct).ConfigureAwait(false);
            }

            var full = await WithCriteriaAsync(draft, ct).ConfigureAwait(false);
            if (Check(full) is { } fault)
            {
                return RouteResult.No(RouteOutcome.Invalid, fault.Code, fault.Message);
            }

            if (await UnknownRuleAsync(draft.RuleIds, ct).ConfigureAwait(false) is { } missing)
            {
                return missing;
            }

            if (await _db.Rules.AnyAsync(rule => rule.Name == draft.Name, ct).ConfigureAwait(false))
            {
                return Taken(draft.Name);
            }

            var now = _time.GetUtcNow();
            var entity = new RoutingEntryEntity { Id = draft.Id, CreatedUtc = now, UpdatedUtc = now };
            await WriteAsync(entity, full, ct).ConfigureAwait(false);
            _db.Rules.Add(entity);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);

            return RouteResult.Done(Read(entity));
        }, ct);

    /// <summary>
    /// Returns one rule, or null when the panel holds none under the number.
    /// </summary>
    public async Task<RouteRule?> FindAsync(long id, CancellationToken ct)
    {
        var found = await _db.Rules
            .Include(rule => rule.Matches).ThenInclude(match => match.Rule)
            .AsNoTracking()
            .FirstOrDefaultAsync(rule => rule.Id == id, ct)
            .ConfigureAwait(false);

        return found is null ? null : Read(found);
    }

    /// <summary>
    /// Adds a rule, giving it the place at the end.
    /// </summary>
    public Task<RouteResult> AddAsync(RouteRule draft, CancellationToken ct, TrafficRule? criterion = null) =>
        _db.AloneAsync(() => AddCoreAsync(draft, ct, criterion), ct);

    public Task<RouteResult?> AddInternetOnlyAsync(IReadOnlyList<long> interfaceIds, string name, string addressesName, CancellationToken ct) =>
        _db.AloneAsync(async () =>
        {
            var ids = interfaceIds.Distinct().ToArray();
            if (ids.Length is 0 or > RouteRules.MaxConditions)
            {
                return RouteResult.No(RouteOutcome.Invalid, "profile-inbounds", "select between one and 64 VPN interfaces");
            }

            var inbounds = await _db.Configs.AsNoTracking().Where(config => ids.Contains(config.Id))
                .OrderBy(config => config.Name).Select(config => config.Name).ToListAsync(ct).ConfigureAwait(false);
            if (inbounds.Count != ids.Length)
            {
                return RouteResult.No(RouteOutcome.Invalid, "profile-inbounds", "one or more VPN interfaces no longer exist");
            }

            var rows = await TableAsync(ct).ConfigureAwait(false);
            var now = _time.GetUtcNow();
            var addresses = await _db.TrafficRules.FirstOrDefaultAsync(
                rule => rule.DefaultKey == RouteDefaults.InternetOnly, ct).ConfigureAwait(false);
            if (addresses is null)
            {
                var names = await _db.TrafficRules.Select(rule => rule.Name).ToListAsync(ct).ConfigureAwait(false);
                addresses = new TrafficRuleEntity
                {
                    DefaultKey = RouteDefaults.InternetOnly,
                    Name = ProfileName(addressesName, names),
                    Targets = string.Join(", ", RouteDefaults.PrivateNetworks),
                    DnsMode = TrafficDnsMode.Default,
                    CreatedUtc = now,
                    UpdatedUtc = now,
                };
            }

            var covered = rows.Where(row => row.Action == RouteAction.Block && row.Protocol == RouteProtocol.Any
                && row.Criteria.Count == 1 && row.Criteria[0].Id == addresses.Id && row.Inbounds.Count > 0
                && row.Clients.Count == 0 && row.Ports.Count == 0 && row.SourcePorts.Count == 0)
                .SelectMany(row => row.Inbounds).ToHashSet(StringComparer.Ordinal);
            var selected = inbounds.Where(inbound => !covered.Contains(inbound)).ToArray();
            if (selected.Length == 0)
            {
                return null;
            }

            var criterion = TrafficRuleStore.Read(addresses);
            var draft = RouteDefaults.Fresh(ProfileName(name, rows.Select(row => row.Name))) with
            {
                Action = RouteAction.Block,
                Inbounds = selected,
                Targets = criterion.Targets,
                Criteria = [criterion],
            };
            if (criterion.Targets.Count == 0)
            {
                return RouteResult.No(RouteOutcome.Invalid, "empty-addresses", "the private networks set is empty");
            }

            if (RouteRules.Check(draft) is { } fault)
            {
                return RouteResult.No(RouteOutcome.Invalid, fault.Code, fault.Message);
            }

            var local = rows.FirstOrDefault(row => row.Criteria is [{ DefaultKey: RouteDefaults.LocalKey }]);
            var position = local?.Position ?? await NextPositionAsync(ct).ConfigureAwait(false);
            if (local is not null)
            {
                var ordered = await _db.Rules.Include(row => row.Matches).ThenInclude(match => match.Rule)
                    .OrderBy(row => row.Position).ThenBy(row => row.Id).ToListAsync(ct).ConfigureAwait(false);
                var index = 1;
                foreach (var row in ordered.Where(row => !IsDefault(row)))
                {
                    if (row.Id == local.Id)
                    {
                        position = index++;
                    }

                    row.Position = index++;
                }
            }

            var entity = new RoutingEntryEntity
            {
                Name = draft.Name,
                Position = position,
                IsEnabled = draft.IsEnabled,
                Action = draft.Action,
                Protocol = draft.Protocol,
                Inbounds = string.Join(", ", draft.Inbounds),
                CreatedUtc = now,
                UpdatedUtc = now,
                Matches = [new RoutingEntryRuleEntity { Rule = addresses }],
            };
            _db.Rules.Add(entity);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            return RouteResult.Done(Read(entity));
        }, ct);

    private static string ProfileName(string name, IEnumerable<string> existing)
    {
        var names = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = name;
        for (var number = 2; names.Contains(candidate); number++)
        {
            var suffix = $" ({number.ToString(System.Globalization.CultureInfo.InvariantCulture)})";
            candidate = name[..Math.Min(name.Length, RouteRules.MaxNameLength - suffix.Length)] + suffix;
        }

        return candidate;
    }

    private async Task<RouteResult> AddCoreAsync(RouteRule draft, CancellationToken ct, TrafficRule? criterion)
    {
        ArgumentNullException.ThrowIfNull(draft);

        if (await _db.Rules.AnyAsync(rule => rule.Name == draft.Name, ct).ConfigureAwait(false))
        {
            return Taken(draft.Name);
        }

        draft = draft with { Id = 0, Position = await NextPositionAsync(ct).ConfigureAwait(false) };
        var full = criterion is null
            ? await WithCriteriaAsync(draft, ct).ConfigureAwait(false)
            : WithInline(draft, criterion);
        if (Policy(full, false, criterion is not null) is { } fault)
        {
            return RouteResult.No(RouteOutcome.Invalid, fault.Code, fault.Message);
        }

        if (await UnknownRuleAsync(full.RuleIds, ct).ConfigureAwait(false) is { } missing)
        {
            return missing;
        }

        if (await new LinkedPaths(_db).CheckAsync(full, null, ct).ConfigureAwait(false) is { } path)
        {
            return RouteResult.No(RouteOutcome.Invalid, path.Code, path.Message);
        }

        var now = _time.GetUtcNow();
        var entity = new RoutingEntryEntity { CreatedUtc = now, UpdatedUtc = now };
        if (criterion is null)
        {
            await WriteAsync(entity, full, ct).ConfigureAwait(false);
        }
        else
        {
            await WriteInlineAsync(entity, full, ct).ConfigureAwait(false);
        }

        _db.Rules.Add(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return RouteResult.Done(Read(entity));
    }

    /// <summary>
    /// Replaces the settings of a rule, keeping its place.
    /// </summary>
    public Task<RouteResult> ChangeAsync(long id, RouteRule draft, CancellationToken ct, TrafficRule? criterion = null) =>
        _db.AloneAsync(() => ChangeCoreAsync(id, draft, ct, criterion), ct);

    private async Task<RouteResult> ChangeCoreAsync(long id, RouteRule draft, CancellationToken ct, TrafficRule? criterion = null)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var entity = await _db.Rules.Include(rule => rule.Matches).ThenInclude(match => match.Rule).FirstOrDefaultAsync(rule => rule.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        if (await _db.Rules.AnyAsync(rule => rule.Name == draft.Name && rule.Id != id, ct).ConfigureAwait(false))
        {
            return Taken(draft.Name);
        }

        var old = Read(entity);
        var isDefault = old.IsDefault;
        draft = draft with { Id = id, Position = entity.Position };
        var full = criterion is null
            ? await WithCriteriaAsync(draft, ct).ConfigureAwait(false)
            : WithInline(draft, criterion);
        if (Policy(full, isDefault, criterion is not null, !old.HasTargets && !Scoped(old)) is { } fault)
        {
            return RouteResult.No(RouteOutcome.Invalid, fault.Code, fault.Message);
        }

        if (await UnknownRuleAsync(full.RuleIds, ct).ConfigureAwait(false) is { } missing)
        {
            return missing;
        }

        if (await new LinkedPaths(_db).CheckAsync(full, old, ct).ConfigureAwait(false) is { } path)
        {
            return RouteResult.No(RouteOutcome.Invalid, path.Code, path.Message);
        }

        if (criterion is null)
        {
            await WriteAsync(entity, full, ct).ConfigureAwait(false);
        }
        else
        {
            await WriteInlineAsync(entity, full, ct).ConfigureAwait(false);
        }
        entity.UpdatedUtc = _time.GetUtcNow();
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return RouteResult.Done(Read(entity));
    }

    /// <summary>
    /// Turns a rule on or off.
    /// </summary>
    public Task<RouteResult> SwitchAsync(long id, bool on, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        var entity = await _db.Rules.Include(rule => rule.Matches).ThenInclude(match => match.Rule).FirstOrDefaultAsync(rule => rule.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        if (IsDefault(entity) && !on)
        {
            return FixedDefault();
        }
        var held = Read(entity);
        if (on && await new LinkedPaths(_db).CheckAsync(held with { IsEnabled = true }, held, ct).ConfigureAwait(false) is { } path)
        {
            return RouteResult.No(RouteOutcome.Invalid, path.Code, path.Message);
        }

        entity.IsEnabled = on;
        entity.UpdatedUtc = _time.GetUtcNow();
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return RouteResult.Done(Read(entity));
    }, ct);

    /// <summary>
    /// Removes a rule.
    /// </summary>
    public async Task<RouteResult> RemoveAsync(long id, CancellationToken ct)
    {
        var entity = await _db.Rules.Include(rule => rule.Matches).ThenInclude(match => match.Rule).FirstOrDefaultAsync(rule => rule.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        var gone = Read(entity);
        if (gone.IsBundled)
        {
            return FixedDefault();
        }
        _db.Rules.Remove(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return RouteResult.Done(gone);
    }

    /// <summary>
    /// Swaps a rule with the one above or below it.
    /// </summary>
    public async Task<RouteResult> MoveAsync(long id, bool up, CancellationToken ct, bool table = false)
    {
        var entity = await _db.Rules.Include(rule => rule.Matches).ThenInclude(match => match.Rule).FirstOrDefaultAsync(rule => rule.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        if (IsDefault(entity))
        {
            return FixedDefault();
        }
        var candidates = await _db.Rules.Include(one => one.Matches).ThenInclude(match => match.Rule)
            .Where(one => (table || one.Id > 0) && (up ? one.Position < entity.Position : one.Position > entity.Position))
            .OrderBy(one => one.Position).ThenBy(one => one.Id).ToListAsync(ct).ConfigureAwait(false);
        var neighbour = up ? candidates.LastOrDefault(one => !IsDefault(one)) : candidates.FirstOrDefault(one => !IsDefault(one));

        if (neighbour is null)
        {
            return RouteResult.Done(Read(entity));
        }

        (entity.Position, neighbour.Position) = (neighbour.Position, entity.Position);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return RouteResult.Done(Read(entity));
    }

    /// <summary>
    /// Puts a rule at a place in the order, counting from one.
    /// </summary>
    public async Task<RouteResult> PlaceAsync(long id, int place, CancellationToken ct, bool table = false)
    {
        var all = await _db.Rules.Include(rule => rule.Matches).ThenInclude(match => match.Rule).OrderBy(rule => rule.Position).ThenBy(rule => rule.Id).ToListAsync(ct).ConfigureAwait(false);
        if (all.Any(rule => rule.Id == id && IsDefault(rule)))
        {
            return FixedDefault();
        }
        var movable = all.Where(rule => (table || rule.Id > 0) && !IsDefault(rule)).ToList();
        var entity = movable.FirstOrDefault(rule => rule.Id == id);
        if (entity is null)
        {
            return Missing(id);
        }

        var positions = movable.Select(rule => rule.Position).ToArray();
        movable.Remove(entity);
        movable.Insert(Math.Clamp(place, 1, movable.Count + 1) - 1, entity);
        for (var at = 0; at < movable.Count; at++)
        {
            movable[at].Position = table ? at + 1 : positions[at];
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return RouteResult.Done(Read(entity));
    }

    public async Task<RouteBasic> ReadBasicAsync(CancellationToken ct)
    {
        var rows = await TableAsync(ct).ConfigureAwait(false);
        return new RouteBasic
        {
            Direct = rows.FirstOrDefault(rule => rule.Id == RouteBasic.DirectId)?.Targets ?? [],
            Block = rows.FirstOrDefault(rule => rule.Id == RouteBasic.BlockId)?.Targets ?? [],
            UpdatedUtc = rows.Select(rule => rule.UpdatedUtc).DefaultIfEmpty().Max(),
        };
    }

    public Task<RouteFault?> SaveBasicAsync(RouteBasic basic, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        if (RouteRules.CheckBasic(basic) is { } fault)
        {
            return fault;
        }
        foreach (var draft in basic.Rules())
        {
            var held = await FindAsync(draft.Id, ct).ConfigureAwait(false);
            if (held is null)
            {
                await ImportExceptionAsync(draft, ct).ConfigureAwait(false);
            }
            else if (!held.Targets.SequenceEqual(draft.Targets))
            {
                await ChangeCoreAsync(held.Id, held with { Targets = draft.Targets, RuleIds = [] }, ct).ConfigureAwait(false);
            }
        }
        foreach (var id in new[] { RouteBasic.DirectId, RouteBasic.BlockId })
        {
            if (!basic.Rules().Any(rule => rule.Id == id))
            {
                await RemoveAsync(id, ct).ConfigureAwait(false);
            }
        }
        return default(RouteFault);
    }, ct);

    private async Task<RouteResult?> UnknownRuleAsync(IReadOnlyList<long> rules, CancellationToken ct)
    {
        if (rules.Distinct().Count() != rules.Count)
        {
            return RouteResult.No(RouteOutcome.Invalid, "duplicate-traffic-rule", "a routing entry repeats a traffic rule");
        }
        var known = await _db.TrafficRules.Where(rule => rules.Contains(rule.Id)).Select(rule => rule.Id).ToListAsync(ct).ConfigureAwait(false);
        return rules.Any(id => !known.Contains(id))
            ? RouteResult.No(RouteOutcome.Invalid, "unknown-traffic-rule", "the routing entry names an unknown traffic rule")
            : null;
    }

    private async Task<RouteRule> WithCriteriaAsync(RouteRule rule, CancellationToken ct)
    {
        if (rule.RuleIds.Count == 0)
        {
            return rule;
        }
        var held = await _db.TrafficRules.AsNoTracking().Where(one => rule.RuleIds.Contains(one.Id)).ToListAsync(ct).ConfigureAwait(false);
        var known = held.ToDictionary(one => one.Id);
        var criteria = rule.RuleIds.Where(known.ContainsKey).Select(id => TrafficRuleStore.Read(known[id])).ToArray();
        return rule with
        {
            Criteria = criteria,
            Targets = [.. criteria.SelectMany(one => one.Targets).Distinct(StringComparer.Ordinal)],
        };
    }

    private static RouteFault? Check(RouteRule rule) =>
        RouteBasic.Holds(rule.Id)
            ? RouteRules.CheckBasic(new RouteBasic { Direct = rule.Targets })
                ?? RouteRules.Check(rule with { Targets = [] })
            : RouteRules.Check(rule);

    private async Task<int> NextPositionAsync(CancellationToken ct)
    {
        var rows = await _db.Rules.Include(row => row.Matches).ThenInclude(match => match.Rule).OrderBy(row => row.Position).ThenBy(row => row.Id).ToListAsync(ct).ConfigureAwait(false);
        var lastRow = rows.LastOrDefault();
        var legacy = lastRow is not null && lastRow.Action == RouteAction.Direct
            && lastRow.Outbound.Length == 0 && lastRow.Protocol == RouteProtocol.Any
            && Parts(lastRow.Clients).Count == 0 && Parts(lastRow.Inbounds).Count == 0
            && Parts(lastRow.Ports).Count == 0 && Parts(lastRow.SourcePorts).Count == 0
            && lastRow.Matches.Count == 1
            && lastRow.Matches.Single().Rule.DefaultKey == "resolver-default"
            && Parts(lastRow.Matches.Single().Rule.Targets).Count == 0 ? lastRow : null;
        var fallback = rows.FirstOrDefault(IsDefault) ?? legacy;
        var last = rows.Where(row => row != fallback).Select(row => row.Position).DefaultIfEmpty(0).Max();
        if (last < int.MaxValue - 1)
        {
            return Math.Max(last, 0) + 1;
        }
        var position = 1;
        foreach (var row in rows.Where(row => row != fallback))
        {
            row.Position = position++;
        }
        if (fallback is not null)
        {
            fallback.Position = IsDefault(fallback) ? int.MaxValue : position + 1;
        }
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        return position;
    }

    /// <summary>
    /// Returns why the client or the endpoint under the name cannot be named by the rules on the list and by no other,
    /// or null when it can.
    /// </summary>
    public async Task<RouteResult?> RefuseNamingAsync(RuleSide side, string name, IReadOnlyCollection<long> rules, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var held = await TableAsync(ct).ConfigureAwait(false);
        var known = held.Select(rule => rule.Id).ToHashSet();
        var strangers = rules.Where(id => !known.Contains(id)).ToArray();
        if (strangers.Length > 0)
        {
            return Missing(strangers[0]);
        }

        foreach (var rule in held)
        {
            var names = rule.Of(side);
            var named = names.Contains(name, side.Comparer());
            var takes = rules.Contains(rule.Id);
            if (takes && !named && names.Count == 0)
            {
                return RouteResult.No(
                    RouteOutcome.Invalid,
                    "rule-for-everyone",
                    $"the rule '{rule.Name}' matches every one, naming '{name}' in it would narrow it");
            }

            if (!takes && named && names.Count == 1)
            {
                return RouteResult.No(
                    RouteOutcome.Invalid,
                    "rule-keeps-last",
                    $"'{name}' is the last one the rule '{rule.Name}' names, without it the rule would match every one");
            }
        }

        return null;
    }

    /// <summary>
    /// Names the client or the endpoint in the rules on the list and takes the name off the other rules.
    /// </summary>
    public async Task NameInAsync(RuleSide side, string name, IReadOnlyCollection<long> rules, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var now = _time.GetUtcNow();
        var comparer = side.Comparer();
        foreach (var entity in await _db.Rules.ToListAsync(ct).ConfigureAwait(false))
        {
            var names = Read(entity).Of(side);
            var takes = rules.Contains(entity.Id);
            if (names.Contains(name, comparer) == takes)
            {
                continue;
            }

            var next = string.Join(", ", takes ? names.Append(name) : names.Where(one => !comparer.Equals(one, name)));
            if (side == RuleSide.Clients)
            {
                entity.Clients = next;
            }
            else
            {
                entity.Inbounds = next;
            }

            entity.UpdatedUtc = now;
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns why the rules on the list cannot leave through the outbound or the balancer under the name while the
    /// rules that leave through it keep doing so, or null when they can.
    /// </summary>
    public async Task<RouteResult?> RefuseLeavingAsync(string way, IReadOnlyCollection<long> rules, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var held = await TableAsync(ct).ConfigureAwait(false);
        var known = held.Select(rule => rule.Id).ToHashSet();
        var strangers = rules.Where(id => !known.Contains(id)).ToArray();
        if (strangers.Length > 0)
        {
            return Missing(strangers[0]);
        }

        foreach (var rule in held)
        {
            var outward = rule.Action == RouteAction.Out;
            var takes = rules.Contains(rule.Id);
            if (outward && !takes && string.Equals(rule.Outbound, way, StringComparison.Ordinal))
            {
                return RouteResult.No(
                    RouteOutcome.Invalid,
                    "way-keeps-rules",
                    $"the rule '{rule.Name}' leaves through '{way}', another way out is picked in the rule");
            }

            if (takes && !outward)
            {
                return RouteResult.No(
                    RouteOutcome.Invalid,
                    "rule-not-out",
                    $"the rule '{rule.Name}' sends its traffic through no outbound");
            }

            if (takes && outward && rule.Outbound != way
                && await new LinkedPaths(_db).CheckAsync(rule with { Outbound = way, ProxyChoice = null }, rule, ct).ConfigureAwait(false) is { } path)
            {
                return RouteResult.No(RouteOutcome.Invalid, path.Code, path.Message);
            }
        }

        return null;
    }

    /// <summary>
    /// Sends the rules on the list out through the outbound or the balancer under the name.
    /// </summary>
    public async Task LeaveThroughAsync(string way, IReadOnlyCollection<long> rules, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var now = _time.GetUtcNow();
        var wanted = rules.Distinct().ToList();
        var found = await _db.Rules.Where(rule => wanted.Contains(rule.Id)).ToListAsync(ct).ConfigureAwait(false);
        foreach (var entity in found.Where(entity => !string.Equals(entity.Outbound, way, StringComparison.Ordinal)))
        {
            entity.Outbound = way;
            entity.ProxyChoice = null;
            entity.UpdatedUtc = now;
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<RouteResult?> CheckLinksAsync(string way, IReadOnlyList<RouteLink> links, CancellationToken ct)
    {
        if (links.Any(one => one is null) || links.Select(one => one.Id).Distinct().Count() != links.Count)
        {
            return RouteResult.No(RouteOutcome.Invalid, "incomplete", "each rule needs one route change");
        }

        var ids = links.Select(one => one.Id).ToArray();
        var rows = await _db.Rules.Include(one => one.Matches).ThenInclude(one => one.Rule)
            .AsNoTracking().Where(one => ids.Contains(one.Id)).ToDictionaryAsync(one => one.Id, ct).ConfigureAwait(false);
        foreach (var link in links)
        {
            if (!rows.TryGetValue(link.Id, out var entity))
            {
                return Missing(link.Id);
            }

            var old = Read(entity);
            if (old.Action != link.FromAction || old.Outbound != link.FromOutbound)
            {
                return RouteResult.No(RouteOutcome.Invalid, "rule-route-changed", $"the route of '{old.Name}' has changed");
            }

            var wasLinked = old.Action == RouteAction.Out && old.Outbound == way;
            var isLinked = link.Action == RouteAction.Out && link.Outbound == way;
            if (wasLinked == isLinked || link.Outbound is null || link.Action is null)
            {
                return RouteResult.No(RouteOutcome.Invalid, "bad-action", "the change must link or unlink the rule");
            }

            var next = old with { Action = link.Action, Outbound = link.Outbound, ProxyChoice = null };
            if (Policy(next, old.IsDefault, false) is { } fault)
            {
                return RouteResult.No(RouteOutcome.Invalid, fault.Code, fault.Message);
            }

            if (next.Action == RouteAction.Out && !isLinked
                && !await _db.Outbounds.AnyAsync(one => one.Name == next.Outbound, ct).ConfigureAwait(false)
                && !await _db.Balancers.AnyAsync(one => one.Name == next.Outbound, ct).ConfigureAwait(false))
            {
                return RouteResult.No(RouteOutcome.Invalid, "unknown-outbound", $"there is no outbound named '{next.Outbound}'");
            }

            if (await new LinkedPaths(_db).CheckAsync(next, old, ct).ConfigureAwait(false) is { } path)
            {
                return RouteResult.No(RouteOutcome.Invalid, path.Code, path.Message);
            }
        }

        return null;
    }

    public async Task ChangeLinksAsync(string way, string savedName, IReadOnlyList<RouteLink> links, CancellationToken ct)
    {
        var byId = links.ToDictionary(one => one.Id);
        var ids = byId.Keys.ToArray();
        var found = await _db.Rules.Where(one => ids.Contains(one.Id)).ToListAsync(ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        foreach (var entity in found)
        {
            var link = byId[entity.Id];
            entity.Action = link.Action;
            entity.Outbound = link.Action != RouteAction.Out ? string.Empty : link.Outbound == way ? savedName : link.Outbound;
            entity.ProxyChoice = null;
            entity.UpdatedUtc = now;
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static bool IsDefault(RoutingEntryEntity entity) =>
        entity.Matches.Count == 1 && entity.Matches.Single().Rule?.DefaultKey == RouteDefaults.FallbackKey;

    private static RouteResult FixedDefault() =>
        RouteResult.No(RouteOutcome.Invalid, "fixed-default-route", "the default route stays enabled and last");

    private static RouteRule WithInline(RouteRule rule, TrafficRule criterion) =>
        rule with { RuleIds = [], Criteria = [criterion], Targets = criterion.Targets };

    private static bool Scoped(RouteRule rule) =>
        rule.Clients.Count != 0 || rule.Inbounds.Count != 0 || rule.Ports.Count != 0
            || rule.SourcePorts.Count != 0 || rule.Protocol != RouteProtocol.Any;

    private static RouteFault? Policy(RouteRule rule, bool isDefault, bool inline, bool wasWildcard = false)
    {
        var scoped = Scoped(rule);
        if (isDefault && (scoped || !rule.IsEnabled || rule.HasTargets
            || rule.Criteria is not [var criterion] || criterion.DnsMode == TrafficDnsMode.Skip
            || !inline && !rule.IsDefault))
        {
            return new RouteFault("bad-default-route", "the default route stays enabled, takes DNS and has no filters");
        }

        if (!isDefault && rule.Criteria.Any(one => one.DefaultKey == RouteDefaults.FallbackKey))
        {
            return new RouteFault("bad-default-route", "the default DNS policy belongs to the default route");
        }

        if (inline && !isDefault && !wasWildcard && !rule.HasTargets && !scoped)
        {
            return new RouteFault("use-default-route", "configure all unmatched traffic in the default route");
        }

        return Check(rule);
    }

    private static RouteResult Missing(long id) =>
        RouteResult.No(RouteOutcome.Unknown, "unknown-rule", $"there is no rule under the number {id}");

    private static RouteResult Taken(string name) =>
        RouteResult.No(RouteOutcome.NameTaken, "name-taken", $"the panel already carries a rule called '{name}'");

    private static RouteRule Read(RoutingEntryEntity entity)
    {
        var criteria = entity.Matches.OrderBy(match => match.Position).Select(match => TrafficRuleStore.Read(match.Rule)).ToArray();
        return new RouteRule
        {
            Id = entity.Id,
            Name = entity.Name,
            Position = entity.Position,
            IsEnabled = entity.IsEnabled,
            Action = entity.Action,
            Outbound = entity.Outbound,
            ProxyChoice = entity.ProxyChoice,
            RuleIds = [.. criteria.Select(rule => rule.Id)],
            Criteria = criteria,
            Targets = [.. criteria.SelectMany(rule => rule.Targets).Distinct(StringComparer.Ordinal)],
            Clients = Parts(entity.Clients),
            Inbounds = Parts(entity.Inbounds),
            Ports = Parts(entity.Ports),
            SourcePorts = Parts(entity.SourcePorts),
            Protocol = entity.Protocol,
            CreatedUtc = entity.CreatedUtc,
            UpdatedUtc = entity.UpdatedUtc,
        };
    }

    private async Task WriteInlineAsync(RoutingEntryEntity entity, RouteRule rule, CancellationToken ct)
    {
        var draft = rule.Criteria.Single();
        var link = entity.Matches.Count == 1 ? entity.Matches.Single() : null;
        var keep = link is not null && !await _db.RoutingEntryRules.AnyAsync(
            one => one.RuleId == link.RuleId && one.EntryId != entity.Id, ct).ConfigureAwait(false);
        var criterion = keep ? link!.Rule : new TrafficRuleEntity
        {
            Name = ProfileName(draft.Name, await _db.TrafficRules.Select(one => one.Name).ToListAsync(ct).ConfigureAwait(false)),
            CreatedUtc = _time.GetUtcNow(),
        };

        if (!keep)
        {
            _db.RoutingEntryRules.RemoveRange(entity.Matches);
            entity.Matches.Clear();
            entity.Matches.Add(new RoutingEntryRuleEntity { Rule = criterion, Position = 0 });
        }

        criterion.UpdatedUtc = _time.GetUtcNow();
        criterion.Targets = string.Join(", ", draft.Targets);
        criterion.DnsMode = draft.DnsMode;
        criterion.Dns = string.Join(", ", draft.Dns);
        criterion.DnsMembers = JsonSerializer.Serialize(draft.DnsMembers);
        WriteSettings(entity, rule);
    }

    private async Task WriteAsync(RoutingEntryEntity entity, RouteRule rule, CancellationToken ct)
    {
        var ids = rule.RuleIds;
        if (ids.Count == 0)
        {
            var store = new TrafficRuleStore(_db, _time);
            var name = rule.Name.Trim();
            var suffix = 1;
            while (await _db.TrafficRules.AnyAsync(one => one.Name == name, ct).ConfigureAwait(false))
            {
                name = rule.Name.Trim()[..Math.Min(rule.Name.Trim().Length, 24)] + "-" + suffix++;
            }
            var made = await store.AddAsync(new TrafficRule { Name = name, Targets = rule.Targets, Dns = AmneziaGeo.Server.Routing.Dns.DnsDefaults.Upstreams }, ct).ConfigureAwait(false);
            if (!made.IsOk)
            {
                throw new InvalidOperationException(made.Message);
            }
            ids = [made.Record!.Id];
        }
        var same = entity.Matches.OrderBy(match => match.Position).Select(match => match.RuleId).SequenceEqual(ids);
        if (!same)
        {
            _db.RoutingEntryRules.RemoveRange(entity.Matches);
            entity.Matches.Clear();
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            var found = await _db.TrafficRules.Where(one => ids.Contains(one.Id)).ToDictionaryAsync(one => one.Id, ct).ConfigureAwait(false);
            for (var at = 0; at < ids.Count; at++)
            {
                entity.Matches.Add(new RoutingEntryRuleEntity { RuleId = ids[at], Position = at, Rule = found[ids[at]] });
            }
        }
        WriteSettings(entity, rule);
    }

    private static void WriteSettings(RoutingEntryEntity entity, RouteRule rule)
    {
        entity.Name = rule.Name.Trim();
        entity.Position = rule.Position;
        entity.IsEnabled = rule.IsEnabled;
        entity.Action = rule.Action;
        entity.Outbound = rule.Outbound.Trim();
        entity.ProxyChoice = rule.Action == RouteAction.Out ? rule.ProxyChoice : null;
        entity.Clients = string.Join(", ", rule.Clients);
        entity.Inbounds = string.Join(", ", rule.Inbounds);
        entity.Ports = string.Join(", ", rule.Ports);
        entity.SourcePorts = string.Join(", ", rule.SourcePorts);
        entity.Protocol = rule.Protocol;
    }

    private static IReadOnlyList<string> Parts(string text) =>
        [.. text.Split(Breaks, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
