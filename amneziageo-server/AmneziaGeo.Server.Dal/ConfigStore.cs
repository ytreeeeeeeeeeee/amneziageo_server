using System.Data;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// What managing an endpoint produced.
/// </summary>
public enum ConfigOutcome
{
    Ok = 0,
    Invalid = 1,
    NameTaken = 2,
    Unknown = 3,
    PortTaken = 4,
    AddressTaken = 5,
    SubnetOverlap = 6,
}

/// <summary>
/// The endpoint a command produced, and why it was refused.
/// </summary>
public sealed record ConfigResult(ConfigOutcome Outcome, string Code, string Message, ServerConfig? Record, ConfigSubnetOverlap? Conflict = null, TunnelAddressConflict? AddressConflict = null)
{
    /// <summary>
    /// Tells whether the command went through.
    /// </summary>
    public bool IsOk => Outcome == ConfigOutcome.Ok;

    /// <summary>
    /// Returns the endpoint a command produced.
    /// </summary>
    public static ConfigResult Done(ServerConfig config) => new(ConfigOutcome.Ok, string.Empty, string.Empty, config);

    /// <summary>
    /// Returns a refusal with the reason behind it.
    /// </summary>
    public static ConfigResult No(ConfigOutcome outcome, string code, string message) => new(outcome, code, message, null);
}

/// <summary>
/// An endpoint whose websocket took a path of its own, the endpoint that kept the path they shared and the TCP port.
/// </summary>
public sealed record SplitPath(string Name, string Keeper, int Port);

/// <summary>
/// Adds, changes and removes the endpoints the panel holds.
/// </summary>
public sealed class ConfigStore
{
    private static readonly char[] Breaks = [',', ' ', '\t', '\n', '\r'];

    private readonly AppDbContext _db;

    private readonly TimeProvider _time;

    /// <summary>
    /// ctor
    /// </summary>
    public ConfigStore(AppDbContext db, TimeProvider? time = null)
    {
        _db = db;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Returns every endpoint the panel holds.
    /// </summary>
    public async Task<IReadOnlyList<ServerConfig>> ListAsync(CancellationToken ct)
    {
        var found = await _db.Configs.AsNoTracking().OrderBy(config => config.Name).ToListAsync(ct).ConfigureAwait(false);

        return [.. found.Select(Read)];
    }

    /// <summary>
    /// Reads selected endpoints for a federation export.
    /// </summary>
    public async Task<IReadOnlyDictionary<long, ServerConfig>> ByIdsAsync(IEnumerable<long> ids, CancellationToken ct)
    {
        var found = new Dictionary<long, ServerConfig>();
        foreach (var batch in ids.Distinct().Chunk(128))
        {
            var rows = await _db.Configs.AsNoTracking().Where(config => batch.Contains(config.Id))
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                var config = Read(row);
                found.Add(row.Id, config);
            }
        }

        return found;
    }

    /// <summary>
    /// Returns one endpoint, or null when the panel holds none under the number.
    /// </summary>
    public async Task<ServerConfig?> FindAsync(long id, CancellationToken ct)
    {
        var found = await _db.Configs.AsNoTracking().FirstOrDefaultAsync(config => config.Id == id, ct).ConfigureAwait(false);

        return found is null ? null : Read(found);
    }

    /// <summary>
    /// Tells whether the services of an endpoint that is turned on answer on a TCP port.
    /// </summary>
    public async Task<bool> ServesAsync(int port, CancellationToken ct) =>
        await _db.Configs
            .AnyAsync(
                config => config.IsEnabled
                    && (config.ServicesPort == port || (config.ServicesPort == 0 && config.ListenPort == port)),
                ct)
            .ConfigureAwait(false)
        || await new TransportProxyStore(_db).ServesAsync(port, ct).ConfigureAwait(false);

    /// <summary>
    /// Returns the endpoint whose websocket comes under a path on a TCP port, on any port when none is named; null when
    /// none does.
    /// </summary>
    public async Task<ServerConfig?> SocketUnderAsync(int? port, string path, CancellationToken ct)
    {
        var wanted = path.Trim('/');
        if (wanted.Length == 0)
        {
            return null;
        }

        var sockets = await _db.Configs
            .AsNoTracking()
            .Where(config => config.WebSocket)
            .OrderBy(config => config.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return sockets
            .Select(Read)
            .FirstOrDefault(config => (port is null || ConfigServices.Port(config) == port)
                && string.Equals(ConfigServices.WebSocketPath(config), wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Gives the websocket of every endpoint that shares its path with an endpoint of a smaller number on one TCP port a
    /// path of its own, and returns the endpoints that took one.
    /// </summary>
    public async Task<IReadOnlyList<SplitPath>> SplitPathsAsync(CancellationToken ct)
    {
        var sockets = await _db.Configs
            .Where(config => config.WebSocket)
            .OrderBy(config => config.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var kept = new List<ServerConfig>();
        var split = new List<SplitPath>();
        foreach (var entity in sockets)
        {
            var config = Read(entity);
            var port = ConfigServices.Port(config);
            var path = ConfigServices.WebSocketPath(config);
            var keeper = kept.FirstOrDefault(one => ConfigServices.Port(one) == port && Same(ConfigServices.WebSocketPath(one), path));
            if (keeper is not null)
            {
                entity.WebSocketPath = ConfigDefaults.WebSocketPath();
                entity.UpdatedUtc = _time.GetUtcNow();
                split.Add(new SplitPath(entity.Name, keeper.Name, port));
                config = Read(entity);
            }

            kept.Add(config);
        }

        if (split.Count > 0)
        {
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return split;
    }

    /// <summary>
    /// Returns the first port from the wanted one up that no endpoint listens on.
    /// </summary>
    public async Task<int> FreePortAsync(int wanted, CancellationToken ct)
    {
        var taken = await _db.Configs.Select(config => config.ListenPort).ToListAsync(ct).ConfigureAwait(false);
        var port = wanted;
        while (port < 65535 && taken.Contains(port))
        {
            port++;
        }

        return port;
    }

    /// <summary>
    /// Adds an endpoint with the settings it carries.
    /// </summary>
    public Task<ConfigResult> AddAsync(ServerConfig draft, CancellationToken ct) =>
        InTransactionAsync(() => AddCoreAsync(draft, ct), ct);

    private async Task<ConfigResult> AddCoreAsync(ServerConfig draft, CancellationToken ct)
    {
        draft = draft.WebSocketPath.Length > 0 ? draft : draft with { WebSocketPath = ConfigDefaults.WebSocketPath() };
        draft = draft with { InboundAccess = draft.InboundAccess ?? InboundAccessPolicy.Upgrade(draft.Inbound, inherited: false) };
        if (ConfigRules.Check(draft) is { } fault)
        {
            return ConfigResult.No(ConfigOutcome.Invalid, fault.Code, fault.Message);
        }

        if (await _db.Configs.AnyAsync(config => config.Name == draft.Name, ct).ConfigureAwait(false)
            || await _db.Outbounds.AnyAsync(one => one.Name == draft.Name, ct).ConfigureAwait(false))
        {
            return ConfigResult.No(
                ConfigOutcome.NameTaken,
                "name-taken",
                $"the panel already carries an endpoint called '{draft.Name}'");
        }

        if (await Ipv6TakenAsync(draft, 0, ct).ConfigureAwait(false) is { } addressTaken)
        {
            return addressTaken;
        }

        if (!await InboundAccessData.KnownAsync(_db, draft.InboundAccess, ct).ConfigureAwait(false))
        {
            return ConfigResult.No(ConfigOutcome.Invalid, "unknown-inbound-client", "an allowed client no longer exists");
        }

        if (await IdentityTakenAsync(draft, 0, ct).ConfigureAwait(false) is { } identity)
        {
            return identity;
        }

        if (await PathTakenAsync(draft, 0, ct).ConfigureAwait(false) is { } busy)
        {
            return busy;
        }

        if (await SubnetConflictAsync(draft with { Id = 0 }, null, ct).ConfigureAwait(false) is { } overlap)
        {
            return overlap;
        }

        var first = !await _db.Configs.AnyAsync(ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var entity = new ConfigEntity { CreatedUtc = now, UpdatedUtc = now };
        Write(entity, draft);
        if (first || draft.IsDefault)
        {
            await DropDefaultAsync(ct).ConfigureAwait(false);
            entity.IsDefault = true;
        }

        _db.Configs.Add(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return ConfigResult.Done(Read(entity));
    }

    /// <summary>
    /// Replaces the settings of an endpoint, carrying its new name into the rules.
    /// </summary>
    public Task<ConfigResult> ChangeAsync(long id, ServerConfig draft, CancellationToken ct) => ChangeAsync(id, draft, null, ct);

    /// <summary>
    /// Withdraws the former endpoint before committing its renamed configuration.
    /// </summary>
    public Task<ConfigResult> ChangeAsync(long id, ServerConfig draft, Func<ServerConfig, CancellationToken, Task>? withdraw, CancellationToken ct) =>
        InTransactionAsync(() => ChangeCoreAsync(id, draft, withdraw, ct), ct);

    private async Task<ConfigResult> ChangeCoreAsync(long id, ServerConfig draft, Func<ServerConfig, CancellationToken, Task>? withdraw, CancellationToken ct)
    {
        var snapshot = await _db.Configs.AsNoTracking().FirstOrDefaultAsync(config => config.Id == id, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            return Missing(id);
        }
        var entity = CurrentConfig(snapshot);

        draft = draft with
        {
            WebSocketPath = draft.WebSocketPath.Length > 0 ? draft.WebSocketPath : entity.WebSocketPath,
            InboundAccess = draft.InboundAccess ?? InboundAccessData.Read(entity.InboundAccessJson)
                ?? InboundAccessPolicy.Upgrade(draft.Inbound, inherited: false),
        };
        if (ConfigRules.Check(draft) is { } fault)
        {
            return ConfigResult.No(ConfigOutcome.Invalid, fault.Code, fault.Message);
        }

        if (await _db.Configs.AnyAsync(config => config.Name == draft.Name && config.Id != id, ct).ConfigureAwait(false)
            || entity.Name != draft.Name && await _db.Outbounds.AnyAsync(one => one.Name == draft.Name, ct).ConfigureAwait(false))
        {
            return ConfigResult.No(
                ConfigOutcome.NameTaken,
                "name-taken",
                $"the panel already carries an endpoint called '{draft.Name}'");
        }

        if (await Ipv6TakenAsync(draft, id, ct).ConfigureAwait(false) is { } addressTaken)
        {
            return addressTaken;
        }

        if (!await InboundAccessData.KnownAsync(_db, draft.InboundAccess, ct).ConfigureAwait(false))
        {
            return ConfigResult.No(ConfigOutcome.Invalid, "unknown-inbound-client", "an allowed client no longer exists");
        }

        if (await IdentityTakenAsync(draft, id, ct).ConfigureAwait(false) is { } identity)
        {
            return identity;
        }

        if (await PathTakenAsync(draft, id, ct).ConfigureAwait(false) is { } busy)
        {
            return busy;
        }

        if (await SubnetConflictAsync(draft with { Id = id }, Read(snapshot), ct).ConfigureAwait(false) is { } overlap)
        {
            return overlap;
        }

        var (plan, members) = await ClientAddressesAsync(draft with { Id = entity.Id }, ct, ConfigIpv6.Automatic(Parts(entity.Address), entity.Ipv6AutoAddress)).ConfigureAwait(false);
        if (plan.Fault is { } addressFault)
        {
            return ConfigResult.No(ConfigOutcome.Invalid, addressFault.Code, addressFault.Message);
        }
        var old = entity.Name;
        if (withdraw is not null && !string.Equals(old, draft.Name, StringComparison.Ordinal))
        {
            await withdraw(Read(entity), ct).ConfigureAwait(false);
        }

        var now = _time.GetUtcNow();
        WriteClientAddresses(plan, members, now);
        Write(entity, draft);
        if (draft.IsDefault && !entity.IsDefault)
        {
            await DropDefaultAsync(ct).ConfigureAwait(false);
            entity.IsDefault = true;
        }

        entity.UpdatedUtc = now;
        await NameFollow.InboundAsync(_db, old, entity.Name, now, ct).ConfigureAwait(false);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return ConfigResult.Done(Read(entity));
    }

    /// <summary>
    /// Adds missing IPv6 addresses to the clients of selected interfaces.
    /// </summary>
    public Task<ConfigResult> SynchronizeClientsAsync(long? id, CancellationToken ct) =>
        InTransactionAsync(() => SynchronizeClientsCoreAsync(id, ct), ct);

    private async Task<ConfigResult> SynchronizeClientsCoreAsync(long? id, CancellationToken ct)
    {
        var snapshots = await _db.Configs.AsNoTracking().Where(one => id == null || one.Id == id).OrderBy(one => one.Id).ToArrayAsync(ct).ConfigureAwait(false);
        var endpoints = snapshots.Select(CurrentConfig).ToArray();
        if (id is { } missing && endpoints.Length == 0)
        {
            return Missing(missing);
        }
        var plans = new List<(ConfigEntity Config, ClientIpv6Plan Plan, ClientEntity[] Members)>();
        foreach (var endpoint in endpoints)
        {
            var (plan, members) = await ClientAddressesAsync(Read(endpoint), ct).ConfigureAwait(false);
            if (plan.Fault is { } fault)
            {
                return ConfigResult.No(ConfigOutcome.Invalid, fault.Code, fault.Message);
            }
            plans.Add((endpoint, plan, members));
        }
        var changed = false;
        var now = _time.GetUtcNow();
        foreach (var (endpoint, plan, members) in plans)
        {
            if (WriteClientAddresses(plan, members, now))
            {
                endpoint.UpdatedUtc = now;
                changed = true;
            }
        }
        if (changed)
        {
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        return endpoints.Length > 0 ? ConfigResult.Done(Read(endpoints[0])) : new ConfigResult(ConfigOutcome.Ok, string.Empty, string.Empty, null);
    }

    private async Task<(ClientIpv6Plan Plan, ClientEntity[] Members)> ClientAddressesAsync(ServerConfig config, CancellationToken ct, string previousAutomatic = "")
    {
        var snapshots = await _db.Clients.AsNoTracking().Where(one => one.ConfigId == config.Id).OrderBy(one => one.Id).ToArrayAsync(ct).ConfigureAwait(false);
        var tracked = _db.ChangeTracker.Entries<ClientEntity>().ToDictionary(one => one.Entity.Id);
        var members = new List<ClientEntity>(snapshots.Length);
        foreach (var snapshot in snapshots)
        {
            if (tracked.TryGetValue(snapshot.Id, out var entry))
            {
                entry.CurrentValues.SetValues(snapshot);
                entry.OriginalValues.SetValues(snapshot);
                entry.State = EntityState.Unchanged;
                members.Add(entry.Entity);
            }
            else
            {
                members.Add(_db.Clients.Attach(snapshot).Entity);
            }
        }
        var reserved = await TunnelAddressConflicts.HeldAsync(_db, ct).ConfigureAwait(false);
        return (ClientIpv6.Plan(config, [.. members.Select(ClientStore.Read)], previousAutomatic, reserved), [.. members]);
    }

    private ConfigEntity CurrentConfig(ConfigEntity snapshot)
    {
        var held = _db.Configs.Local.FirstOrDefault(one => one.Id == snapshot.Id);
        if (held is null)
        {
            return _db.Configs.Attach(snapshot).Entity;
        }
        var entry = _db.Entry(held);
        entry.CurrentValues.SetValues(snapshot);
        entry.OriginalValues.SetValues(snapshot);
        entry.State = EntityState.Unchanged;
        return held;
    }

    private static bool WriteClientAddresses(ClientIpv6Plan plan, IReadOnlyList<ClientEntity> members, DateTimeOffset now)
    {
        var projected = plan.Clients.ToDictionary(one => one.Id);
        var changed = false;
        foreach (var member in members)
        {
            var addresses = projected[member.Id].Address;
            if (!Parts(member.Address).SequenceEqual(addresses))
            {
                member.Address = string.Join(", ", addresses);
                member.UpdatedUtc = now;
                changed = true;
            }
        }
        return changed;
    }

    private async Task<ConfigResult> InTransactionAsync(Func<Task<ConfigResult>> write, CancellationToken ct)
    {
        if (_db.Database.CurrentTransaction is not null)
        {
            return await write().ConfigureAwait(false);
        }
        var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
        await using var owned = transaction.ConfigureAwait(false);
        var result = await write().ConfigureAwait(false);
        if (result.IsOk)
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        return result;
    }

    /// <summary>
    /// Turns an endpoint on or off.
    /// </summary>
    public Task<ConfigResult> SwitchAsync(long id, bool on, CancellationToken ct) =>
        InTransactionAsync(() => SwitchCoreAsync(id, on, ct), ct);

    private async Task<ConfigResult> SwitchCoreAsync(long id, bool on, CancellationToken ct)
    {
        var held = await _db.Configs.FirstOrDefaultAsync(row => row.Id == id, ct).ConfigureAwait(false);
        if (held is null)
        {
            return Missing(id);
        }

        if (on)
        {
            var previous = Read(held);
            var proposed = previous with { IsEnabled = true };
            if (await IdentityTakenAsync(proposed, id, ct).ConfigureAwait(false) is { } identity)
            {
                return identity;
            }

            if (await SubnetConflictAsync(proposed, previous, ct).ConfigureAwait(false) is { } overlap)
            {
                return overlap;
            }
        }

        held.IsEnabled = on;
        held.UpdatedUtc = _time.GetUtcNow();
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return ConfigResult.Done(Read(held));
    }

    /// <summary>
    /// Turns the websocket of an endpoint on or off.
    /// </summary>
    public async Task<ConfigResult> WebSocketAsync(long id, bool on, CancellationToken ct)
    {
        var held = await _db.Configs.FirstOrDefaultAsync(row => row.Id == id, ct).ConfigureAwait(false);
        if (held is null)
        {
            return Missing(id);
        }

        held.WebSocket = on;
        held.UpdatedUtc = _time.GetUtcNow();
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return ConfigResult.Done(Read(held));
    }

    /// <summary>
    /// Holds the ports of an endpoint open in the firewall of the host, or leaves them to the host.
    /// </summary>
    public async Task<ConfigResult> OpenedAsync(long id, bool on, CancellationToken ct)
    {
        var held = await _db.Configs.FirstOrDefaultAsync(row => row.Id == id, ct).ConfigureAwait(false);
        if (held is null)
        {
            return Missing(id);
        }

        held.Opened = on;
        held.UpdatedUtc = _time.GetUtcNow();
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return ConfigResult.Done(Read(held));
    }

    /// <summary>
    /// Makes an endpoint the one a new client starts on.
    /// </summary>
    public async Task<ConfigResult> DefaultAsync(long id, CancellationToken ct)
    {
        var held = await _db.Configs.FirstOrDefaultAsync(row => row.Id == id, ct).ConfigureAwait(false);
        if (held is null)
        {
            return Missing(id);
        }

        if (!held.IsDefault)
        {
            await DropDefaultAsync(ct).ConfigureAwait(false);
            held.IsDefault = true;
            held.UpdatedUtc = _time.GetUtcNow();
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return ConfigResult.Done(Read(held));
    }

    /// <summary>
    /// Removes an endpoint, handing the default mark to the next endpoint in order.
    /// </summary>
    public Task<ConfigResult> RemoveAsync(long id, CancellationToken ct) => RemoveAsync(id, null, ct);

    /// <summary>
    /// Withdraws the endpoint before removing its stored configuration.
    /// </summary>
    public async Task<ConfigResult> RemoveAsync(long id, Func<ServerConfig, CancellationToken, Task>? withdraw, CancellationToken ct)
    {
        var entity = await _db.Configs.FirstOrDefaultAsync(config => config.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        var gone = Read(entity);
        if (withdraw is not null)
        {
            await withdraw(gone, ct).ConfigureAwait(false);
        }

        var now = _time.GetUtcNow();
        var clients = await _db.Clients
            .Where(client => client.ConfigId == id)
            .Select(client => client.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        await NameFollow.GoneAsync(_db, RuleSide.Clients, clients, now, ct).ConfigureAwait(false);
        await NameFollow.GoneAsync(_db, RuleSide.Inbounds, [entity.Name], now, ct).ConfigureAwait(false);
        var goneIds = await _db.Clients.Where(one => one.ConfigId == id).Select(one => one.Id).ToListAsync(ct).ConfigureAwait(false);
        await InboundAccessData.ForgetAsync(_db, goneIds, ct).ConfigureAwait(false);
        _db.Configs.Remove(entity);
        if (entity.IsDefault
            && await _db.Configs.Where(config => config.Id != id).OrderBy(config => config.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false)
                is { } next)
        {
            next.IsDefault = true;
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return ConfigResult.Done(gone);
    }

    // Takes the default mark off every endpoint.
    private async Task DropDefaultAsync(CancellationToken ct)
    {
        foreach (var held in await _db.Configs.Where(config => config.IsDefault).ToListAsync(ct).ConfigureAwait(false))
        {
            held.IsDefault = false;
        }
    }

    private static ConfigResult Missing(long id) =>
        ConfigResult.No(ConfigOutcome.Unknown, "unknown-config", $"there is no endpoint under the number {id}");

    // Returns the refusal when the websocket of the draft comes under the very path the websocket of another endpoint,
    // the panel or the subscriptions answer under on its TCP port.
    private async Task<ConfigResult?> PathTakenAsync(ServerConfig draft, long id, CancellationToken ct)
    {
        if (!draft.WebSocket)
        {
            return null;
        }

        var port = ConfigServices.Port(draft);
        var path = ConfigServices.WebSocketPath(draft);
        if (await new TransportProxyStore(_db).UnderAsync(port, path, id, ct).ConfigureAwait(false) is { } proxy)
        {
            return Taken($"the proxy {proxy.Name} comes under '/{path}' on TCP port {port}");
        }

        var sockets = await _db.Configs
            .AsNoTracking()
            .Where(config => config.WebSocket && config.Id != id)
            .OrderBy(config => config.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var other = sockets
            .Select(Read)
            .FirstOrDefault(config => ConfigServices.Port(config) == port && Same(ConfigServices.WebSocketPath(config), path));
        if (other is not null)
        {
            return Taken($"the websocket of {other.Name} comes under '/{path}' on TCP port {port}");
        }

        var panel = await _db.Set<PanelEntity>().AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (panel is not null && panel.Port == port && Same(panel.Path, path))
        {
            return Taken($"the panel answers under '/{path}/' on TCP port {port}");
        }

        var feed = await _db.Set<SubscriptionEntity>().AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (feed is null || !feed.IsEnabled || (feed.Separate && (panel is null || feed.Port != panel.Port || port != panel.Port)))
        {
            return null;
        }

        return Same(feed.Path, path) ? Taken($"the subscriptions answer under '/{path}/' on TCP port {port}") : null;
    }

    private static bool Same(string path, string socket) =>
        string.Equals(path.Trim('/'), socket, StringComparison.OrdinalIgnoreCase);

    private static ConfigResult Taken(string message) =>
        ConfigResult.No(ConfigOutcome.PortTaken, "websocket-path-taken", message);

    /// <summary>
    /// Checks conflicts introduced by the proposed interface.
    /// </summary>
    public async Task<ConfigResult?> SubnetConflictAsync(ServerConfig draft, ServerConfig? previous, CancellationToken ct)
    {
        if (!draft.IsEnabled)
        {
            return null;
        }

        var others = await _db.Configs.AsNoTracking().Where(one => one.Id != draft.Id && one.IsEnabled)
            .OrderBy(one => one.Id).ToArrayAsync(ct).ConfigureAwait(false);
        var conflict = ConfigSubnets.Conflict(draft, others.Select(Read), previous);
        if (conflict is not null)
        {
            return new ConfigResult(ConfigOutcome.SubnetOverlap, "config-subnet-overlap",
                $"{conflict.Name} ({conflict.Range}) overlaps {conflict.OtherName} ({conflict.OtherRange})", null, conflict);
        }

        return await TunnelAddressConflicts.InterfaceAsync(_db, draft, previous, ct).ConfigureAwait(false) is { } addressConflict
            ? AddressTaken(addressConflict) : null;
    }

    private static ConfigResult AddressTaken(TunnelAddressConflict conflict) =>
        new(ConfigOutcome.AddressTaken, TunnelAddressConflict.Error, conflict.Describe(), null, AddressConflict: conflict);

    private async Task<ConfigResult?> IdentityTakenAsync(ServerConfig draft, long id, CancellationToken ct)
    {
        if (!draft.IsEnabled)
        {
            return null;
        }

        var key = Curve25519.PublicOf(draft.PrivateKey);
        var others = await _db.Configs.AsNoTracking().Where(one => one.Id != id && one.IsEnabled && one.ListenPort == draft.ListenPort)
            .ToListAsync(ct).ConfigureAwait(false);
        return others.Any(one => Curve25519.PublicOf(one.PrivateKey) == key)
            ? ConfigResult.No(ConfigOutcome.PortTaken, "udp-identity-taken", "VPN interfaces on one UDP port require distinct server keys") : null;
    }

    private async Task<ConfigResult?> Ipv6TakenAsync(ServerConfig config, long self, CancellationToken ct)
    {
        var automatic = ConfigIpv6.Automatic(config.Address, config.Ipv6AutoAddress);
        if (automatic.Length == 0)
        {
            return null;
        }
        var own = AmneziaGeo.Server.Awg.Device.AwgAllowedIp.Parse(automatic);
        var occupied = await _db.Configs.AsNoTracking().Where(one => one.Id != self).Select(one => one.Address).ToListAsync(ct).ConfigureAwait(false);
        return occupied.SelectMany(Parts).Any(text => AmneziaGeo.Server.Awg.Device.AwgAllowedIp.TryParse(text, out var range) && range.IsSix && ConfigIpv6.Overlap(own, range))
            ? ConfigResult.No(ConfigOutcome.AddressTaken, "ipv6-auto-address-taken", "another interface carries the automatic IPv6 subnet")
            : null;
    }

    private static ServerConfig Read(ConfigEntity entity) => new()
    {
        Id = entity.Id,
        Name = entity.Name,
        Host = entity.Host,
        ListenPort = entity.ListenPort,
        UdpPrivate = entity.UdpPrivate,
        Address = Parts(entity.Address),
        Ipv6AutoAddress = entity.Ipv6AutoAddress,
        Dns = Parts(entity.Dns),
        AllowedIps = Parts(entity.AllowedIps),
        Mtu = entity.Mtu,
        Keepalive = entity.Keepalive,
        OfflineAfter = entity.OfflineAfter,
        IsEnabled = entity.IsEnabled,
        IsDefault = entity.IsDefault,
        RequireUpdate = entity.RequireUpdate,
        Nat = entity.Nat,
        Opened = entity.Opened,
        Inbound = (ClientInbound)entity.Inbound,
        InboundAccess = InboundAccessData.Read(entity.InboundAccessJson),
        WebSocket = entity.WebSocket,
        ServicesPort = entity.ServicesPort,
        WebSocketPath = entity.WebSocketPath,
        Blocked = Parts(entity.Blocked),
        PrivateKey = entity.PrivateKey,
        PublicKey = entity.PublicKey,
        PresharedKey = entity.PresharedKey,
        CreatedUtc = entity.CreatedUtc,
        UpdatedUtc = entity.UpdatedUtc,
        Obfuscation = Obfuscations.Of(entity),
        CpsProfile = entity.CpsProfile,
    };

    private static void Write(ConfigEntity entity, ServerConfig config)
    {
        entity.Name = config.Name;
        entity.Host = config.Host.Trim();
        entity.ListenPort = config.ListenPort;
        entity.UdpPrivate = config.UdpPrivate;
        entity.Address = string.Join(", ", config.Address);
        entity.Ipv6AutoAddress = ConfigIpv6.Automatic(config.Address, config.Ipv6AutoAddress);
        entity.Dns = string.Join(", ", config.Dns);
        entity.AllowedIps = string.Join(", ", config.AllowedIps);
        entity.Mtu = config.Mtu;
        entity.Keepalive = config.Keepalive;
        entity.OfflineAfter = config.OfflineAfter;
        entity.IsEnabled = config.IsEnabled;
        entity.RequireUpdate = config.RequireUpdate;
        entity.Nat = config.Nat;
        entity.Opened = config.Opened;
        entity.Inbound = (int)config.Inbound;
        entity.InboundAccessJson = InboundAccessData.Write(config.InboundAccess);
        entity.WebSocket = config.WebSocket;
        entity.ServicesPort = config.ServicesPort;
        entity.WebSocketPath = config.WebSocketPath;
        entity.Blocked = string.Join(", ", config.Blocked);
        entity.PrivateKey = config.PrivateKey;
        entity.PublicKey = Curve25519.PublicOf(config.PrivateKey);
        entity.PresharedKey = config.PresharedKey.Trim();
        Obfuscations.Write(entity, config.Obfuscation);
        entity.CpsProfile = config.CpsProfile;
    }

    private static IReadOnlyList<string> Parts(string text) =>
        [.. text.Split(Breaks, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
