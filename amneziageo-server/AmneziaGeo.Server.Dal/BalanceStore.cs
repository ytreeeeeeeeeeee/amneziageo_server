using AmneziaGeo.Server.Routing.Balance;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// What managing a balancer produced.
/// </summary>
public enum BalanceOutcome
{
    Ok = 0,
    Invalid = 1,
    NameTaken = 2,
    Unknown = 3,
}

/// <summary>
/// The balancer a command produced, and why it was refused.
/// </summary>
public sealed record BalanceResult(BalanceOutcome Outcome, string Code, string Message, Balancer? Record)
{
    /// <summary>
    /// Tells whether the command went through.
    /// </summary>
    public bool IsOk => Outcome == BalanceOutcome.Ok;

    /// <summary>
    /// Returns the balancer a command produced.
    /// </summary>
    public static BalanceResult Done(Balancer balancer) =>
        new(BalanceOutcome.Ok, string.Empty, string.Empty, balancer);

    /// <summary>
    /// Returns a refusal with the reason behind it.
    /// </summary>
    public static BalanceResult No(BalanceOutcome outcome, string code, string message) =>
        new(outcome, code, message, null);
}

/// <summary>
/// Adds, changes and removes the balancers the panel holds.
/// </summary>
public sealed class BalanceStore
{
    private static readonly char[] Breaks = [',', ' ', '\t', '\n', '\r'];

    private readonly AppDbContext _db;

    private readonly TimeProvider _time;

    /// <summary>
    /// ctor
    /// </summary>
    public BalanceStore(AppDbContext db, TimeProvider? time = null)
    {
        _db = db;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Returns every balancer the panel holds, in the order they are read in.
    /// </summary>
    public async Task<IReadOnlyList<Balancer>> ListAsync(CancellationToken ct)
    {
        var found = await _db.Balancers
            .AsNoTracking()
            .OrderBy(balancer => balancer.Position).ThenBy(balancer => balancer.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return [.. found.Select(Read)];
    }

    /// <summary>
    /// Checks whether the panel holds any balancers.
    /// </summary>
    public Task<bool> AnyAsync(CancellationToken ct) => _db.Balancers.AnyAsync(ct);

    /// <summary>
    /// Returns one balancer, or null when the panel holds none under the number.
    /// </summary>
    public async Task<Balancer?> FindAsync(long id, CancellationToken ct)
    {
        var found = await _db.Balancers
            .AsNoTracking()
            .FirstOrDefaultAsync(balancer => balancer.Id == id, ct)
            .ConfigureAwait(false);

        return found is null ? null : Read(found);
    }

    /// <summary>
    /// Adds a balancer, giving it the place at the end.
    /// </summary>
    public Task<BalanceResult> AddAsync(Balancer draft, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(draft);

        if (await TakenAsync(draft.Name, 0, ct).ConfigureAwait(false))
        {
            return Taken(draft.Name);
        }

        var full = draft with { Position = await NextPositionAsync(ct).ConfigureAwait(false), Strategy = BalanceStrategy.Current(draft.Strategy) };
        if (BalanceRules.Check(full) is { } fault)
        {
            return BalanceResult.No(BalanceOutcome.Invalid, fault.Code, fault.Message);
        }

        var now = _time.GetUtcNow();
        if (await new LinkedPaths(_db).CheckAsync(full, null, ct).ConfigureAwait(false) is { } path)
        {
            return BalanceResult.No(BalanceOutcome.Invalid, path.Code, path.Message);
        }

        var entity = new BalancerEntity { CreatedUtc = now, UpdatedUtc = now };
        Write(entity, full);

        _db.Balancers.Add(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return BalanceResult.Done(Read(entity));
    }, ct);

    /// <summary>
    /// Replaces the settings of a balancer, keeping its place and carrying a new name into what names it.
    /// </summary>
    public Task<BalanceResult> ChangeAsync(long id, Balancer draft, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(draft);

        var entity = await _db.Balancers
            .FirstOrDefaultAsync(balancer => balancer.Id == id, ct)
            .ConfigureAwait(false);

        if (entity is null)
        {
            return Missing(id);
        }

        if (await TakenAsync(draft.Name, id, ct).ConfigureAwait(false))
        {
            return Taken(draft.Name);
        }

        var full = draft with { Position = entity.Position, Strategy = BalanceStrategy.Current(draft.Strategy) };
        if (BalanceRules.Check(full) is { } fault)
        {
            return BalanceResult.No(BalanceOutcome.Invalid, fault.Code, fault.Message);
        }

        if (await new LinkedPaths(_db).CheckAsync(full, Read(entity), ct).ConfigureAwait(false) is { } path)
        {
            return BalanceResult.No(BalanceOutcome.Invalid, path.Code, path.Message);
        }

        var old = entity.Name;
        var now = _time.GetUtcNow();
        Write(entity, full);
        entity.UpdatedUtc = now;
        await NameFollow.WayAsync(_db, old, entity.Name, now, ct).ConfigureAwait(false);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return BalanceResult.Done(Read(entity));
    }, ct);

    /// <summary>
    /// Turns a balancer on or off.
    /// </summary>
    public Task<BalanceResult> SwitchAsync(long id, bool on, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        var entity = await _db.Balancers
            .FirstOrDefaultAsync(balancer => balancer.Id == id, ct)
            .ConfigureAwait(false);

        if (entity is null)
        {
            return Missing(id);
        }

        var held = Read(entity);
        if (on && await new LinkedPaths(_db).CheckAsync(held with { IsEnabled = true }, held, ct).ConfigureAwait(false) is { } path)
        {
            return BalanceResult.No(BalanceOutcome.Invalid, path.Code, path.Message);
        }

        entity.IsEnabled = on;
        entity.UpdatedUtc = _time.GetUtcNow();
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return BalanceResult.Done(Read(entity));
    }, ct);

    /// <summary>
    /// Moves a balancer one place.
    /// </summary>
    public Task<BalanceResult> MoveAsync(long id, bool up, CancellationToken ct, long? targetId = null) => _db.AloneAsync(async () =>
    {
        var all = await _db.Balancers.OrderBy(one => one.Position).ThenBy(one => one.Id).ToListAsync(ct).ConfigureAwait(false);
        var index = all.FindIndex(one => one.Id == id);
        if (index < 0)
        {
            return Missing(id);
        }

        var held = all[index];
        var target = targetId.HasValue ? all.FindIndex(one => one.Id == targetId.Value) : index + (up ? -1 : 1);
        if (targetId.HasValue && target < 0)
        {
            return Missing(targetId.Value);
        }

        var next = targetId.HasValue ? RowOrder.Destination(index, target, up) : target;
        if (next >= 0 && next < all.Count && next != index)
        {
            all.RemoveAt(index);
            all.Insert(next, held);
            for (var at = 0; at < all.Count; at++)
            {
                all[at].Position = at + 1;
            }

            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return BalanceResult.Done(Read(held));
    }, ct);

    /// <summary>
    /// Orders the selected balancers.
    /// </summary>
    public Task OrderAsync(IReadOnlyList<long> ids, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        if (ids.Count < 2)
        {
            return;
        }

        var all = await _db.Balancers.OrderBy(one => one.Position).ThenBy(one => one.Id).ToListAsync(ct).ConfigureAwait(false);
        var selected = all.Where(one => ids.Contains(one.Id)).ToDictionary(one => one.Id);
        using var ordered = ids.Where(selected.ContainsKey).Select(id => selected[id]).GetEnumerator();
        for (var at = 0; at < all.Count; at++)
        {
            if (selected.ContainsKey(all[at].Id) && ordered.MoveNext())
            {
                ordered.Current.Position = at + 1;
            }
            else
            {
                all[at].Position = at + 1;
            }
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
    }, ct);

    /// <summary>
    /// Removes a balancer and reroutes its rules.
    /// </summary>
    public Task<BalanceResult> RemoveAsync(long id, CancellationToken ct, IReadOnlyList<RouteLink>? links = null) => _db.AloneAsync(async () =>
    {
        var entity = await _db.Balancers
            .FirstOrDefaultAsync(balancer => balancer.Id == id, ct)
            .ConfigureAwait(false);

        if (entity is null)
        {
            return Missing(id);
        }

        var name = entity.Name;
        var referenceIds = await _db.Rules.Where(rule => rule.Outbound == name)
            .Select(rule => rule.Id).ToListAsync(ct).ConfigureAwait(false);
        var references = referenceIds.ToHashSet();
        var changes = links ?? [];
        if (changes.Count != references.Count || changes.Any(link => link is null || !references.Contains(link.Id)))
        {
            return BalanceResult.No(
                BalanceOutcome.Invalid,
                "balancer-in-use",
                $"select a new route for each rule using the balancer '{name}'");
        }

        if (changes.Count > 0)
        {
            var rules = new RouteStore(_db, _time);
            if (await rules.CheckLinksAsync(name, changes, ct).ConfigureAwait(false) is { } invalid)
            {
                return BalanceResult.No(BalanceOutcome.Invalid, invalid.Code, invalid.Message);
            }

            await rules.ChangeLinksAsync(name, name, changes, ct).ConfigureAwait(false);
        }

        var gone = Read(entity);
        _db.Balancers.Remove(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return BalanceResult.Done(gone);
    }, ct);

    /// <summary>
    /// Returns why the outbound cannot be held by the balancers on the list and by no other, or null when it can.
    /// </summary>
    public async Task<BalanceResult?> RefuseHoldersAsync(string outbound, IReadOnlyCollection<long> balancers, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(balancers);

        var held = await _db.Balancers.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var known = held.Select(one => one.Id).ToHashSet();
        var stranger = balancers.FirstOrDefault(id => !known.Contains(id));
        if (stranger > 0)
        {
            return Missing(stranger);
        }

        foreach (var entity in held)
        {
            var members = Parts(entity.Members);
            var holds = members.Contains(outbound, StringComparer.Ordinal);
            var takes = balancers.Contains(entity.Id);
            if (holds && !takes && members.Count == 1)
            {
                return BalanceResult.No(
                    BalanceOutcome.Invalid,
                    "no-members",
                    $"'{outbound}' is the last outbound of the balancer '{entity.Name}'");
            }

            if (!holds && takes && members.Count >= BalanceRules.MaxMembers)
            {
                return BalanceResult.No(
                    BalanceOutcome.Invalid,
                    "too-many-members",
                    $"the balancer '{entity.Name}' picks from at most {BalanceRules.MaxMembers} outbounds");
            }

            if (!holds && takes)
            {
                var current = Read(entity);
                if (await new LinkedPaths(_db).CheckAsync(current with { Members = [.. members, outbound] }, current, ct).ConfigureAwait(false) is { } path)
                {
                    return BalanceResult.No(BalanceOutcome.Invalid, path.Code, path.Message);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Puts the outbound last in the balancers on the list and takes it out of the other balancers.
    /// </summary>
    public async Task HoldAsync(string outbound, IReadOnlyCollection<long> balancers, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(balancers);

        var now = _time.GetUtcNow();
        var held = await _db.Balancers.ToListAsync(ct).ConfigureAwait(false);
        foreach (var entity in held)
        {
            var members = Parts(entity.Members);
            var takes = balancers.Contains(entity.Id);
            if (members.Contains(outbound, StringComparer.Ordinal) == takes)
            {
                continue;
            }

            var next = takes ? members.Append(outbound) : members.Where(member => member != outbound);
            entity.Members = string.Join(", ", next);
            if (!takes)
            {
                var choices = LinkedPaths.ReadChoices(entity.ProxyChoices);
                choices.Remove(outbound);
                entity.ProxyChoices = LinkedPaths.WriteChoices(choices);
            }
            entity.UpdatedUtc = now;
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private async Task<bool> TakenAsync(string name, long id, CancellationToken ct)
    {
        var body = name.Trim();
        if (await _db.Balancers.AnyAsync(one => one.Name == body && one.Id != id, ct).ConfigureAwait(false))
        {
            return true;
        }

        return await _db.Outbounds.AnyAsync(one => one.Name == body, ct).ConfigureAwait(false);
    }

    private async Task<int> NextPositionAsync(CancellationToken ct)
    {
        var last = await _db.Balancers
            .MaxAsync(balancer => (int?)balancer.Position, ct)
            .ConfigureAwait(false);

        return (last ?? 0) + 1;
    }

    private static BalanceResult Missing(long id) =>
        BalanceResult.No(BalanceOutcome.Unknown, "unknown-balancer", $"there is no balancer under the number {id}");

    private static BalanceResult Taken(string name) =>
        BalanceResult.No(BalanceOutcome.NameTaken, "name-taken", $"the panel already carries '{name}'");

    private static Balancer Read(BalancerEntity entity) => new()
    {
        Id = entity.Id,
        Name = entity.Name,
        Position = entity.Position,
        IsEnabled = entity.IsEnabled,
        Strategy = BalanceStrategy.Current(entity.Strategy),
        Members = Parts(entity.Members),
        ProxyChoices = LinkedPaths.ReadChoices(entity.ProxyChoices),
        Dns = Parts(entity.Dns),
        CreatedUtc = entity.CreatedUtc,
        UpdatedUtc = entity.UpdatedUtc,
    };

    private static void Write(BalancerEntity entity, Balancer balancer)
    {
        entity.Dns = string.Join(", ", balancer.Dns);
        entity.Name = balancer.Name.Trim();
        entity.Position = balancer.Position;
        entity.IsEnabled = balancer.IsEnabled;
        entity.Strategy = balancer.Strategy;
        entity.Members = string.Join(", ", balancer.Members);
        entity.ProxyChoices = LinkedPaths.WriteChoices(balancer.ProxyChoices);
    }

    private static IReadOnlyList<string> Parts(string text) =>
        [.. text.Split(Breaks, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
