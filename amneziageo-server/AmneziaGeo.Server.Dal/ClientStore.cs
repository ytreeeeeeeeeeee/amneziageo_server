using System.Data;
using System.Net;
using System.Runtime.CompilerServices;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Core.Crypto;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// What managing a client produced.
/// </summary>
public enum ClientOutcome
{
    Ok = 0,
    Invalid = 1,
    NameTaken = 2,
    Unknown = 3,
    KeyTaken = 4,
    AddressTaken = 5,
    UnknownConfig = 6,
    UnknownTemplate = 7,
    Changed = 8,
}

/// <summary>
/// The client a command produced, and why it was refused.
/// </summary>
public sealed record ClientResult(ClientOutcome Outcome, string Code, string Message, TunnelClient? Record, TunnelAddressConflict? AddressConflict = null)
{
    /// <summary>
    /// Tells whether the command went through.
    /// </summary>
    public bool IsOk => Outcome == ClientOutcome.Ok;

    /// <summary>
    /// Returns the client a command produced.
    /// </summary>
    public static ClientResult Done(TunnelClient client) => new(ClientOutcome.Ok, string.Empty, string.Empty, client);

    /// <summary>
    /// Returns a refusal with the reason behind it.
    /// </summary>
    public static ClientResult No(ClientOutcome outcome, string code, string message) =>
        new(outcome, code, message, null);
}

/// <summary>
/// The clients a command over many of them went through with and the ones it refused.
/// </summary>
public sealed record ClientBatch(IReadOnlyList<TunnelClient> Done, IReadOnlyList<ClientBatchFault> Failed);

/// <summary>
/// A client a command over many of them refused, and why.
/// </summary>
public sealed record ClientBatchFault(long Id, string Code, string Message, TunnelAddressConflict? AddressConflict = null);

/// <summary>
/// Adds, changes and removes the clients the panel holds.
/// </summary>
public sealed class ClientStore
{
    private static readonly char[] Breaks = [',', ' ', '\t', '\n', '\r'];

    private static readonly ConditionalWeakTable<AppDbContext, SemaphoreSlim> Writes = new();

    private readonly AppDbContext _db;

    private readonly TimeProvider _time;

    /// <summary>
    /// ctor
    /// </summary>
    public ClientStore(AppDbContext db, TimeProvider? time = null)
    {
        _db = db;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Returns every client the panel holds.
    /// </summary>
    public async Task<IReadOnlyList<TunnelClient>> ListAsync(CancellationToken ct)
    {
        var found = await _db.Clients.AsNoTracking()
            .OrderBy(client => client.ConfigId)
            .ThenBy(client => client.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return [.. found.Select(Read)];
    }

    /// <summary>
    /// Returns client names and addresses for the connection log.
    /// </summary>
    public async Task<IReadOnlyList<(string Name, IReadOnlyList<string> Addresses)>> LogAddressesAsync(CancellationToken ct)
    {
        var found = await _db.Clients.AsNoTracking()
            .OrderBy(client => client.ConfigId)
            .ThenBy(client => client.Name)
            .Select(client => new { client.Name, client.Address })
            .ToListAsync(ct).ConfigureAwait(false);

        return [.. found.Select(client => (client.Name, Parts(client.Address)))];
    }

    /// <summary>
    /// Returns the clients of one endpoint.
    /// </summary>
    public async Task<IReadOnlyList<TunnelClient>> ListAsync(long configId, CancellationToken ct)
    {
        var found = await _db.Clients.AsNoTracking()
            .Where(client => client.ConfigId == configId)
            .OrderBy(client => client.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return [.. found.Select(Read)];
    }

    /// <summary>
    /// Returns the clients a subscription carries.
    /// </summary>
    public async Task<IReadOnlyList<TunnelClient>> SubscribedAsync(string id, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(id))
        {
            return [];
        }

        var found = await _db.Clients.AsNoTracking()
            .Where(client => client.SubscriptionId == id)
            .OrderBy(client => client.ConfigId)
            .ThenBy(client => client.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return [.. found.Select(Read)];
    }

    /// <summary>
    /// Checks whether a subscription carries a public key.
    /// </summary>
    public Task<bool> SubscriptionHasKeyAsync(string id, string publicKey, CancellationToken ct) =>
        string.IsNullOrEmpty(id) ? Task.FromResult(false)
            : _db.Clients.AnyAsync(client => client.SubscriptionId == id && client.PublicKey == publicKey, ct);

    /// <summary>
    /// Reads selected clients for a federation export.
    /// </summary>
    public async Task<IReadOnlyDictionary<long, TunnelClient>> ByIdsAsync(IEnumerable<long> ids, CancellationToken ct)
    {
        var found = new Dictionary<long, TunnelClient>();
        foreach (var batch in ids.Distinct().Chunk(128))
        {
            var rows = await _db.Clients.AsNoTracking().Where(client => batch.Contains(client.Id))
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                var client = Read(row);
                found.Add(row.Id, client);
            }
        }

        return found;
    }

    /// <summary>
    /// Returns one client, or null when the panel holds none under the number.
    /// </summary>
    public async Task<TunnelClient?> FindAsync(long id, CancellationToken ct)
    {
        var found = await _db.Clients.AsNoTracking().FirstOrDefaultAsync(client => client.Id == id, ct)
            .ConfigureAwait(false);

        return found is null ? null : Read(found);
    }

    /// <summary>
    /// Returns the client that carries a public key, or null when the panel holds none.
    /// </summary>
    public async Task<TunnelClient?> FindByKeyAsync(string publicKey, CancellationToken ct)
    {
        if (publicKey is not { Length: > 0 })
        {
            return null;
        }

        var found = await _db.Clients.AsNoTracking()
            .FirstOrDefaultAsync(client => client.PublicKey == publicKey, ct)
            .ConfigureAwait(false);

        return found is null ? null : Read(found);
    }

    /// <summary>
    /// Lists reserved addresses for a client of an endpoint.
    /// </summary>
    public async Task<IReadOnlyList<string>> AddressesAsync(long configId, CancellationToken ct)
    {
        var found = await _db.Clients.AsNoTracking()
            .Where(client => client.ConfigId == configId)
            .Select(client => client.Address)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return [.. found.SelectMany(Parts), .. await TunnelAddressConflicts.HeldAsync(_db, ct).ConfigureAwait(false)];
    }

    /// <summary>
    /// Lists the addresses reserved by linked servers.
    /// </summary>
    public Task<IReadOnlyList<string>> ReservedLinkedAddressesAsync(CancellationToken ct) =>
        TunnelAddressConflicts.HeldAsync(_db, ct);

    /// <summary>
    /// Returns the wanted name, or the first name under it no client of the panel carries.
    /// </summary>
    public async Task<string> FreeNameAsync(string wanted, CancellationToken ct)
    {
        var found = await _db.Clients.AsNoTracking()
            .Select(client => client.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var held = new HashSet<string>(found, StringComparer.OrdinalIgnoreCase);
        if (!held.Contains(wanted))
        {
            return wanted;
        }

        var number = 2;
        while (held.Contains($"{wanted}-{number}"))
        {
            number++;
        }

        return $"{wanted}-{number}";
    }

    /// <summary>
    /// Adds a client with the settings it carries, a client without an address on the first free one of its endpoint.
    /// </summary>
    public async Task<ClientResult> AddAsync(TunnelClient draft, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(draft);

        return await InTurnAsync(() => AddInTurnAsync(Whole(draft), ct), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds a client a host already carries, under a free name, with the addresses the host gave it and a subscription.
    /// </summary>
    public async Task<ClientResult> ImportAsync(TunnelClient draft, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(draft);

        return await InTurnAsync(() => ImportInTurnAsync(Subscribed(Whole(draft)), ct), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds the clients a host already carries one by one, passing over the keys the panel holds.
    /// </summary>
    public async Task<ClientImportReport> ImportAllAsync(IReadOnlyList<TunnelClient> drafts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(drafts);

        var taken = 0;
        var held = 0;
        var renamed = new List<ClientRename>();
        var refused = new List<ClientRefusal>();
        foreach (var draft in drafts)
        {
            var result = await ImportAsync(draft, ct).ConfigureAwait(false);
            if (result.IsOk)
            {
                taken++;
                if (!string.Equals(result.Record!.Name, draft.Name.Trim(), StringComparison.Ordinal))
                {
                    renamed.Add(new ClientRename(draft.Name, result.Record.Name));
                }

                continue;
            }

            if (result.Outcome == ClientOutcome.KeyTaken)
            {
                held++;

                continue;
            }

            refused.Add(new ClientRefusal(draft.Name, result.Code, result.Message));
        }

        return new ClientImportReport(taken, held, renamed, refused);
    }

    /// <summary>
    /// Replaces the settings of a client, carrying its new name into the rules.
    /// </summary>
    public async Task<ClientResult> ChangeAsync(long id, TunnelClient draft, CancellationToken ct, long? expectedConfigId = null,
        bool replaceProxyIds = true)
    {
        ArgumentNullException.ThrowIfNull(draft);

        return await InTurnAsync(() => ChangeInTurnAsync(id, draft, expectedConfigId, replaceProxyIds, ct), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Turns a client on or off.
    /// </summary>
    public Task<ClientResult> SwitchAsync(long id, bool on, CancellationToken ct) => InTurnAsync(async () =>
    {
        var entity = await _db.Clients.FirstOrDefaultAsync(client => client.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        var held = Read(entity);
        if (await TunnelAddressConflicts.ClientAsync(_db, held with { IsEnabled = on }, held, ct).ConfigureAwait(false) is { } conflict)
        {
            return Conflict(conflict);
        }

        var now = _time.GetUtcNow();
        entity.IsEnabled = on;
        entity.UpdatedUtc = now;
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return ClientResult.Done(Read(entity));
    }, ct);

    /// <summary>
    /// Removes a client.
    /// </summary>
    public async Task<ClientResult> RemoveAsync(long id, CancellationToken ct)
    {
        var entity = await _db.Clients.FirstOrDefaultAsync(client => client.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        var gone = Read(entity);
        await NameFollow.GoneAsync(_db, RuleSide.Clients, [entity.Name], _time.GetUtcNow(), ct).ConfigureAwait(false);
        await InboundAccessData.ForgetAsync(_db, [id], ct).ConfigureAwait(false);
        _db.Clients.Remove(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return ClientResult.Done(gone);
    }

    /// <summary>
    /// Keeps whether the application of a client takes the signal to disconnect.
    /// </summary>
    public Task NoteRefusalAsync(long id, bool refused, CancellationToken ct) =>
        _db.Clients.Where(client => client.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(client => client.DisconnectRefused, refused), ct);

    /// <summary>
    /// Keeps which clients were last handed a file that names the resolver of the panel and which a file that does not,
    /// and tells whether that changed for any of them.
    /// </summary>
    public async Task<bool> NoteResolverAsync(
        IReadOnlyCollection<long> named,
        IReadOnlyCollection<long> unnamed,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(named);
        ArgumentNullException.ThrowIfNull(unnamed);

        var changed = 0;
        if (named.Count > 0)
        {
            changed += await _db.Clients.Where(client => named.Contains(client.Id) && !client.ResolverHanded)
                .ExecuteUpdateAsync(setters => setters.SetProperty(client => client.ResolverHanded, true), ct)
                .ConfigureAwait(false);
        }

        if (unnamed.Count > 0)
        {
            changed += await _db.Clients.Where(client => unnamed.Contains(client.Id) && client.ResolverHanded)
                .ExecuteUpdateAsync(setters => setters.SetProperty(client => client.ResolverHanded, false), ct)
                .ConfigureAwait(false);
        }

        return changed > 0;
    }

    /// <summary>
    /// Returns the clients that hold a file that names the resolver of the panel.
    /// </summary>
    public async Task<IReadOnlyList<long>> ResolverHeldAsync(CancellationToken ct) =>
        await _db.Clients.AsNoTracking()
            .Where(client => client.ResolverHanded)
            .Select(client => client.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

    /// <summary>
    /// Returns how many clients that are on hold a file that names the resolver of the panel.
    /// </summary>
    public Task<int> ResolverHoldersAsync(CancellationToken ct) =>
        _db.Clients.CountAsync(client => client.IsEnabled && client.ResolverHanded, ct);

    /// <summary>
    /// Turns clients on or off one by one.
    /// </summary>
    public async Task<ClientBatch> SwitchAllAsync(IReadOnlyList<long> ids, bool on, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var done = new List<TunnelClient>();
        var failed = new List<ClientBatchFault>();
        foreach (var id in ids.Distinct())
        {
            var result = await SwitchAsync(id, on, ct).ConfigureAwait(false);
            if (result.IsOk)
            {
                done.Add(result.Record!);
            }
            else
            {
                failed.Add(new ClientBatchFault(id, result.Code, result.Message, result.AddressConflict));
            }
        }

        return new ClientBatch(done, failed);
    }

    /// <summary>
    /// Removes clients one by one.
    /// </summary>
    public async Task<ClientBatch> RemoveAllAsync(IReadOnlyList<long> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var done = new List<TunnelClient>();
        var failed = new List<ClientBatchFault>();
        foreach (var id in ids.Distinct())
        {
            var result = await RemoveAsync(id, ct).ConfigureAwait(false);
            if (result.IsOk)
            {
                done.Add(result.Record!);
            }
            else
            {
                failed.Add(new ClientBatchFault(id, result.Code, result.Message));
            }
        }

        return new ClientBatch(done, failed);
    }

    // Lets one write of the clients through at a time.
    private async Task<ClientResult> InTurnAsync(Func<Task<ClientResult>> write, CancellationToken ct)
    {
        var gate = Writes.GetValue(_db, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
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
        finally
        {
            gate.Release();
        }
    }

    private async Task<ClientResult> AddInTurnAsync(TunnelClient draft, CancellationToken ct)
    {
        var placed = await PlacedAsync(draft, ct).ConfigureAwait(false);
        var (wanted, fault) = await CompletedAsync(placed, 0, ct).ConfigureAwait(false);
        return fault is not null ? ClientResult.No(ClientOutcome.Invalid, fault.Code, fault.Message)
            : await InsertAsync(wanted, fit: true, ct).ConfigureAwait(false);
    }

    private async Task<ClientResult> ImportInTurnAsync(TunnelClient wanted, CancellationToken ct)
    {
        if (await KeyHeldAsync(wanted.PublicKey, 0, ct).ConfigureAwait(false))
        {
            return KeyTaken();
        }

        var free = await FreeNameAsync(wanted.Name, ct).ConfigureAwait(false);

        return await InsertAsync(wanted with { Name = free }, fit: false, ct).ConfigureAwait(false);
    }

    public Task<ClientResult> RestoreMoveAsync(TunnelClient before, TunnelClient moved, CancellationToken ct) =>
        InTurnAsync(async () =>
        {
            var entity = await _db.Clients.FirstOrDefaultAsync(client => client.Id == before.Id
                && client.ConfigId == moved.ConfigId && client.UpdatedUtc == moved.UpdatedUtc, ct).ConfigureAwait(false);
            if (entity is null)
            {
                return Changed();
            }

            if (await Refusal(before, before.Id, fit: false, ct, moved).ConfigureAwait(false) is { } refusal)
            {
                return refusal;
            }

            var name = entity.Name;
            Write(entity, before);
            entity.ConfigId = before.ConfigId;
            entity.UpdatedUtc = _time.GetUtcNow();
            await NameFollow.ClientAsync(_db, name, before.Name, entity.UpdatedUtc, ct).ConfigureAwait(false);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
            return ClientResult.Done(Read(entity));
        }, ct);

    private async Task<ClientResult> ChangeInTurnAsync(long id, TunnelClient draft, long? expectedConfigId, bool replaceProxyIds, CancellationToken ct)
    {
        var entity = await _db.Clients.FirstOrDefaultAsync(client => client.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        if (expectedConfigId is { } expected && expected != entity.ConfigId)
        {
            return Changed();
        }

        var previousProxies = TransportProxyStore.ReadIds(entity.ProxyIds);
        var selected = Whole(draft) with
        {
            ConfigId = draft.ConfigId > 0 ? draft.ConfigId : entity.ConfigId,
            InboundAccess = draft.InboundAccess ?? InboundAccessData.Read(entity.InboundAccessJson)
                ?? InboundAccessPolicy.Upgrade(draft.Inbound, inherited: true),
            ProxyIds = replaceProxyIds ? draft.ProxyIds : previousProxies,
        };
        if (replaceProxyIds && await TransportProxyStore.CheckIdsAsync(_db, selected.ProxyIds, previousProxies, ct).ConfigureAwait(false) is { } proxyFault)
        {
            return ClientResult.No(ClientOutcome.Invalid, proxyFault.Code, proxyFault.Message);
        }
        var moving = selected.ConfigId != entity.ConfigId;
        if (moving && selected.IsEnabled && await _db.Configs.AnyAsync(
                config => config.Id == selected.ConfigId && !config.IsEnabled, ct).ConfigureAwait(false))
        {
            return ClientResult.No(ClientOutcome.Invalid, "client-target-disabled", "the target interface is disabled");
        }

        var previous = Parts(entity.Address);
        var automatic = moving && (selected.Address.Count == 0 || selected.Address.SequenceEqual(previous));
        var (wanted, fault) = automatic
            ? await RelocatedAsync(selected, previous, ct).ConfigureAwait(false)
            : await CompletedAsync(selected, id, ct).ConfigureAwait(false);
        if (fault is not null)
        {
            return ClientResult.No(ClientOutcome.Invalid, fault.Code, fault.Message);
        }
        if (await Refusal(wanted, id, fit: true, ct, Read(entity)).ConfigureAwait(false) is { } refusal)
        {
            return refusal;
        }

        var old = entity.Name;
        var now = _time.GetUtcNow();
        Write(entity, wanted);
        entity.ConfigId = wanted.ConfigId;
        entity.UpdatedUtc = now;
        await NameFollow.ClientAsync(_db, old, entity.Name, now, ct).ConfigureAwait(false);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return ClientResult.Done(Read(entity));
    }

    // Gives a client that carries no address the first free one of its endpoint.
    private async Task<TunnelClient> PlacedAsync(TunnelClient draft, CancellationToken ct)
    {
        if (draft.Address.Count > 0)
        {
            return draft;
        }

        var ranges = await _db.Configs.AsNoTracking()
            .Where(config => config.Id == draft.ConfigId)
            .Select(config => config.Address)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        if (ranges is null)
        {
            return draft;
        }

        var own = Parts(ranges);
        var taken = await AddressesAsync(draft.ConfigId, ct).ConfigureAwait(false);

        return draft with { Address = ClientPool.Free(own, [.. taken, .. own]) };
    }

    private async Task<(TunnelClient Client, ClientFault? Fault)> RelocatedAsync(TunnelClient draft, IReadOnlyList<string> previous, CancellationToken ct)
    {
        var ranges = await _db.Configs.AsNoTracking().Where(one => one.Id == draft.ConfigId)
            .Select(one => one.Address).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (ranges is null)
        {
            return (draft, null);
        }

        var taken = await AddressesAsync(draft.ConfigId, ct).ConfigureAwait(false);
        var pick = ClientPool.Relocate(Parts(ranges), previous, taken);
        return (draft with { Address = pick.Addresses }, pick.Fault);
    }

    private async Task<(TunnelClient Client, ClientFault? Fault)> CompletedAsync(TunnelClient draft, long id, CancellationToken ct)
    {
        if (draft.Address.Count == 0)
        {
            return (draft, null);
        }
        var ranges = await _db.Configs.AsNoTracking().Where(one => one.Id == draft.ConfigId).Select(one => one.Address).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (ranges is null)
        {
            return (draft, null);
        }
        var held = await _db.Clients.AsNoTracking().Where(one => one.ConfigId == draft.ConfigId && one.Id != id).Select(one => one.Address).ToArrayAsync(ct).ConfigureAwait(false);
        var reserved = await TunnelAddressConflicts.HeldAsync(_db, ct).ConfigureAwait(false);
        var pick = ClientIpv6.Complete(Parts(ranges), draft.Address, held.SelectMany(Parts), reserved);
        return (draft with { Address = pick.Addresses }, pick.Fault);
    }

    private async Task<ClientResult> InsertAsync(TunnelClient wanted, bool fit, CancellationToken ct)
    {
        if (await TransportProxyStore.CheckIdsAsync(_db, wanted.ProxyIds, null, ct).ConfigureAwait(false) is { } proxyFault)
        {
            return ClientResult.No(ClientOutcome.Invalid, proxyFault.Code, proxyFault.Message);
        }

        if (await Refusal(wanted, 0, fit, ct).ConfigureAwait(false) is { } refusal)
        {
            return refusal;
        }

        var now = _time.GetUtcNow();
        var entity = new ClientEntity { ConfigId = wanted.ConfigId, CreatedUtc = now, UpdatedUtc = now };
        Write(entity, wanted);

        _db.Clients.Add(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return ClientResult.Done(Read(entity));
    }

    private async Task<ClientResult?> Refusal(TunnelClient draft, long id, bool fit, CancellationToken ct, TunnelClient? previous = null)
    {
        if (ClientRules.Check(draft) is { } fault)
        {
            return ClientResult.No(ClientOutcome.Invalid, fault.Code, fault.Message);
        }

        if (!await InboundAccessData.KnownAsync(_db, draft.InboundAccess, ct).ConfigureAwait(false))
        {
            return ClientResult.No(ClientOutcome.Invalid, "unknown-inbound-client", "an allowed client no longer exists");
        }

        var ranges = await _db.Configs.AsNoTracking()
            .Where(config => config.Id == draft.ConfigId)
            .Select(config => config.Address)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        if (ranges is null)
        {
            return ClientResult.No(
                ClientOutcome.UnknownConfig,
                "unknown-config",
                $"there is no endpoint under the number {draft.ConfigId}");
        }

        if (fit && ClientPool.Fit(Parts(ranges), draft.Address) is { } misfit)
        {
            return ClientResult.No(ClientOutcome.Invalid, misfit.Code, misfit.Message);
        }

        if (draft.TemplateId is { } template
            && !await _db.Templates.AnyAsync(one => one.Id == template, ct).ConfigureAwait(false))
        {
            return ClientResult.No(
                ClientOutcome.UnknownTemplate,
                "unknown-template",
                $"there is no template under the number {template}");
        }

        if (await _db.Clients.AnyAsync(
                client => EF.Functions.Collate(client.Name, "NOCASE") == draft.Name && client.Id != id,
                ct)
            .ConfigureAwait(false))
        {
            return ClientResult.No(
                ClientOutcome.NameTaken,
                "client-name-taken",
                $"another client already carries the name '{draft.Name}'");
        }

        if (await KeyHeldAsync(draft.PublicKey, id, ct).ConfigureAwait(false))
        {
            return KeyTaken();
        }

        var held = await _db.Clients.AsNoTracking()
            .Where(client => client.ConfigId == draft.ConfigId && client.Id != id)
            .Select(client => client.Address)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var taken = new HashSet<IPAddress>(held.SelectMany(Parts).Select(Point).OfType<IPAddress>());
        foreach (var address in draft.Address)
        {
            if (Point(address) is { } point && taken.Contains(point))
            {
                return ClientResult.No(
                    ClientOutcome.AddressTaken,
                    "client-address-taken",
                    $"another client of the endpoint already carries {point}");
            }
        }

        return await TunnelAddressConflicts.ClientAsync(_db, draft, previous, ct).ConfigureAwait(false) is { } conflict
            ? Conflict(conflict) : null;
    }

    private static ClientResult Conflict(TunnelAddressConflict conflict) =>
        new(ClientOutcome.AddressTaken, TunnelAddressConflict.Error, conflict.Describe(), null, conflict);

    private Task<bool> KeyHeldAsync(string key, long id, CancellationToken ct) =>
        _db.Clients.AnyAsync(client => client.PublicKey == key && client.Id != id, ct);

    private static ClientResult KeyTaken() =>
        ClientResult.No(ClientOutcome.KeyTaken, "client-key-taken", "another client already carries this public key");

    private static ClientResult Changed() =>
        ClientResult.No(ClientOutcome.Changed, "client-changed", "the client changed while the request was in progress");

    private static ClientResult Missing(long id) =>
        ClientResult.No(ClientOutcome.Unknown, "unknown-client", $"there is no client under the number {id}");

    internal static TunnelClient Read(ClientEntity entity) => new()
    {
        Id = entity.Id,
        ConfigId = entity.ConfigId,
        Name = entity.Name,
        PrivateKey = entity.PrivateKey,
        PublicKey = entity.PublicKey,
        PresharedKey = entity.PresharedKey,
        Address = Parts(entity.Address),
        IsEnabled = entity.IsEnabled,
        Note = entity.Note,
        TemplateId = entity.TemplateId,
        ProxyIds = TransportProxyStore.ReadIds(entity.ProxyIds),
        DnsMode = (DnsChoice)entity.DnsMode,
        Dns = Parts(entity.Dns),
        SubscriptionId = entity.SubscriptionId,
        DailyLimit = entity.DailyLimit,
        Limits = TrafficLimitsData.Read(entity.LimitsJson),
        OverrideLimits = entity.OverrideLimits,
        Inbound = (ClientInbound)entity.Inbound,
        InboundAccess = InboundAccessData.Read(entity.InboundAccessJson),
        Disconnect = entity.Disconnect,
        DisconnectRefused = entity.DisconnectRefused,
        CreatedUtc = entity.CreatedUtc,
        UpdatedUtc = entity.UpdatedUtc,
    };

    private static void Write(ClientEntity entity, TunnelClient client)
    {
        entity.Name = client.Name.Trim();
        entity.PrivateKey = client.PrivateKey.Trim();
        entity.PublicKey = client.PublicKey;
        entity.PresharedKey = client.PresharedKey.Trim();
        entity.Address = string.Join(", ", client.Address);
        entity.IsEnabled = client.IsEnabled;
        entity.Note = client.Note.Trim();
        entity.TemplateId = client.TemplateId;
        entity.ProxyIds = client.ProxyIds is { } proxies ? string.Join(", ", proxies.Distinct()) : null;
        entity.DnsMode = (int)client.DnsMode;
        entity.Dns = string.Join(", ", client.Dns);
        entity.SubscriptionId = client.SubscriptionId.Trim();
        entity.DailyLimit = client.DailyLimit;
        entity.LimitsJson = TrafficLimitsData.Write(client.Limits);
        entity.OverrideLimits = client.OverrideLimits;
        entity.Inbound = (int)client.Inbound;
        entity.InboundAccessJson = InboundAccessData.Write(client.InboundAccess);
        entity.Disconnect = client.Disconnect;
    }

    private static TunnelClient Whole(TunnelClient draft) => draft with
    {
        InboundAccess = draft.InboundAccess ?? InboundAccessPolicy.Upgrade(draft.Inbound, inherited: true),
        Name = draft.Name.Trim(),
        PrivateKey = draft.PrivateKey.Trim(),
        PublicKey = Key(draft),
        PresharedKey = draft.PresharedKey.Trim(),
        Note = draft.Note.Trim(),
        SubscriptionId = draft.SubscriptionId.Trim(),
    };

    private static TunnelClient Subscribed(TunnelClient client) =>
        client.SubscriptionId.Length > 0 ? client : client with { SubscriptionId = ClientDefaults.SubscriptionId() };

    private static string Key(TunnelClient client) =>
        Curve25519.IsKey(client.PrivateKey) ? Curve25519.PublicOf(client.PrivateKey) : client.PublicKey.Trim();

    private static IPAddress? Point(string address) =>
        AwgAllowedIp.TryParse(address, out var found) ? found.Address : null;

    private static IReadOnlyList<string> Parts(string text) =>
        [.. text.Split(Breaks, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
