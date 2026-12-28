using AmneziaGeo.Server.Api.Proxies;
using System.Security.Cryptography;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Api.Firewall;
using AmneziaGeo.Server.Api.Dns;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Api.Rules;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Host;

namespace AmneziaGeo.Server.Api.Configs;

/// <summary>
/// The routes the server endpoints are managed through.
/// </summary>
public static partial class ConfigEndpoints
{
    /// <summary>
    /// Maps the endpoint management routes.
    /// </summary>
    public static IEndpointRouteBuilder MapConfigs(this IEndpointRouteBuilder routes)
    {
        var reading = routes.MapGroup("/api/configs").RequireScope(Scopes.ReadState);
        reading.MapGet("/", ListAsync);
        reading.MapGet("/{id:long}", FindAsync);

        var writing = routes.MapGroup("/api/configs").RequireScope(Scopes.ManageInterfaces);
        writing.AddEndpointFilter<UdpChangesFilter>();
        writing.AddEndpointFilter(AmneziaGeo.Server.Api.Clients.InboundAccessApplication.CheckAsync);
        writing.MapGet("/draft", DraftAsync);
        writing.MapPost("/ipv6", Ipv6Async);
        writing.MapPost("/keys", Keys);
        writing.MapPost("/cps/{profile}", SignatureProfile);
        writing.MapPost("/preshared", Preshared);
        writing.MapPost("/import", Import);
        writing.MapPost("/", AddAsync).Recheck(ServiceChanges.Interface).NotifyPeers("amnezia", "subscriptions");
        writing.MapPost("/apply", ApplyAllAsync).Recheck(ServiceChanges.Interface).NotifyPeers("amnezia", "subscriptions");
        writing.MapPost("/{id:long}/apply", ApplyAsync).Recheck(ServiceChanges.Interface).NotifyPeers("amnezia", "subscriptions");
        writing.MapPost("/{id:long}/switch", SwitchAsync).Recheck(ServiceChanges.Interface).NotifyPeers("amnezia", "subscriptions");
        writing.MapPost("/{id:long}/open", OpenAsync).Recheck(ServiceChanges.Interface).NotifyPeers("amnezia", "subscriptions");
        writing.MapPost("/{id:long}/default", DefaultAsync);
        writing.MapPut("/{id:long}", ChangeAsync).Recheck(ServiceChanges.Interface).NotifyPeers("amnezia", "subscriptions");
        writing.MapPost("/{id:long}/preview", PreviewAsync);
        writing.MapGet("/{id:long}/pending", PendingAsync);
        writing.MapPost("/{id:long}/pending/apply", ApplyPendingAsync).Recheck(ServiceChanges.Interface).NotifyPeers("amnezia", "subscriptions");
        writing.MapDelete("/{id:long}/pending", CancelPendingAsync);
        writing.MapDelete("/{id:long}", RemoveAsync).Recheck(ServiceChanges.Interface).NotifyPeers("amnezia", "subscriptions");

        return routes;
    }

    private static async Task<IResult> ListAsync(HttpContext context, ConfigStore store, CancellationToken ct)
    {
        var found = await store.ListAsync(ct).ConfigureAwait(false);
        var secrets = Secrets(context);

        return Results.Ok(found.Select(config => Describe(config, secrets, found)).ToArray());
    }

    private static async Task<IResult> FindAsync(long id, HttpContext context, ConfigStore store, CancellationToken ct)
    {
        var found = await store.FindAsync(id, ct).ConfigureAwait(false);

        return found is null
            ? Refuse(StatusCodes.Status404NotFound, "unknown-config", $"there is no endpoint under the number {id}")
            : Results.Ok(Describe(found, Secrets(context), await store.ListAsync(ct).ConfigureAwait(false)));
    }

    private static async Task<IResult> DraftAsync(
        string? name,
        HttpContext context,
        ConfigStore store,
        PanelStore panels,
        WebOptions options,
        IIpv6Probe ipv6,
        CancellationToken ct)
    {
        var wanted = string.IsNullOrWhiteSpace(name) ? "awg0" : name.Trim();
        var endpoints = await store.ListAsync(ct).ConfigureAwait(false);
        var address = ConfigSubnets.Suggest(endpoints);
        var fresh = ConfigDefaults.Fresh(wanted) with { Address = address is null ? [] : [address] };
        var port = await store.FreePortAsync(fresh.ListenPort, ct).ConfigureAwait(false);
        var host = ConfigHosts.Guess(
            endpoints,
            await panels.ReadAsync(ct).ConfigureAwait(false),
            options.CertificateRoot,
            context.Request.Host.Host,
            PanelChoices.Addresses());

        var reach = await ipv6.CheckAsync(ct).ConfigureAwait(false);
        var plan = ConfigIpv6.Refresh(fresh.Address, string.Empty, reach.Available,
            await Ipv6ReservedAsync(store, null, ct).ConfigureAwait(false));
        return Results.Ok(ConfigAnswers.Config(fresh with { ListenPort = port, Host = host, Address = plan.Address, Ipv6AutoAddress = plan.AutomaticAddress }, true));
    }

    private static IResult Keys()
    {
        var pair = Curve25519.Create();

        return Results.Ok(new KeyPairResponse(pair.PrivateKey, pair.PublicKey));
    }

    internal static IResult SignatureProfile(string profile)
    {
        var packet = CpsProfiles.Create(profile);
        return packet is null ? Results.NotFound() : Results.Ok(new { I1 = packet });
    }

    private static IResult Preshared() =>
        Results.Ok(new KeyResponse(Convert.ToBase64String(RandomNumberGenerator.GetBytes(Curve25519.KeySize))));

    private static async Task<IResult> Import(ConfigImportRequest request, AppDbContext db, CancellationToken ct)
    {
        var name = (request.Name ?? string.Empty).Trim();
        var result = ConfigImport.Read(request.Text, name);
        if (result.Config is not { } config)
        {
            return Refuse(StatusCodes.Status400BadRequest, result.Fault!.Code, result.Fault.Message);
        }
        if (name.Length == 0)
        {
            config = config with { Name = InterfaceNames.Suggest(config.Address.FirstOrDefault(), await ImportNames.ReadAsync(db, ct).ConfigureAwait(false), "awg0") };
        }
        if (ConfigRules.CheckName(config.Name) is { } fault)
        {
            return Refuse(StatusCodes.Status400BadRequest, fault.Code, fault.Message);
        }
        if (await TunnelAddressConflicts.InterfaceAsync(db, config, null, ct).ConfigureAwait(false) is { } conflict)
        {
            return Results.Conflict(new { error = TunnelAddressConflict.Error, message = conflict.Describe(), conflict });
        }

        return Results.Ok(ConfigAnswers.Config(config, true));
    }

    private static async Task<IResult> AddAsync(
        ConfigRequest request,
        HttpContext http,
        ConfigStore store,
        ClientStore clients,
        RouteStore rules,
        EndpointHost host,
        EndpointKeeper keeper,
        RouteApplier routes,
        DnsHost resolver,
        ServiceServer services,
        FirewallApplier firewall,
        CancellationToken ct)
    {
        var draft = ConfigAnswers.Draft(request);
        if (ConfigRules.CheckReach(draft) is { } unreached)
        {
            return Refuse(StatusCodes.Status400BadRequest, unreached.Code, unreached.Message);
        }

        var listed = await RuleNaming.AddedAsync(rules, RuleSide.Inbounds, draft.Name, request.Rules, ct).ConfigureAwait(false);
        if (await RuleNaming.RefuseAsync(http, rules, RuleSide.Inbounds, draft.Name, listed, ct).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        using var hold = await keeper.HoldAsync(ct).ConfigureAwait(false);
        if (await store.SubnetConflictAsync(draft, null, ct).ConfigureAwait(false) is { } overlap)
        {
            return Explain(overlap);
        }

        if (await services.CheckUdpAsync(ct, draft).ConfigureAwait(false) is { } udp)
        {
            return Refuse(409, udp.Error, udp.Message);
        }

        var result = await store.AddAsync(draft, ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        http.Items[AmneziaGeo.Server.Api.Clients.InboundAccessApplication.CreatedId] = result.Record!.Id;
        await RuleNaming.NameAsync(rules, RuleSide.Inbounds, result.Record!.Name, listed, ct).ConfigureAwait(false);
        await services.PrepareUdpAsync(ct).ConfigureAwait(false);
        var raised = await RaiseAsync(store, clients, host, keeper, result.Record!, ct).ConfigureAwait(false);
        await routes.SettleAsync(ct).ConfigureAwait(false);
        await resolver.RebindAsync(ct).ConfigureAwait(false);
        var proxy = await ServicesAsync(store, services, result.Record!.Id, ct).ConfigureAwait(false);
        await firewall.SettleAsync(ct).ConfigureAwait(false);

        return Settled(
            raised,
            proxy,
            result.Record!.Id,
            Results.Created($"/api/configs/{result.Record!.Id}", ConfigAnswers.Config(result.Record, true)));
    }

    private static async Task<IResult> ChangeAsync(
        long id,
        ConfigRequest request,
        HttpContext http,
        ConfigStore store,
        ConfigDraftStore drafts,
        ConfigChangeReader changes,
        ClientStore clients,
        RouteStore rules,
        EndpointHost host,
        EndpointKeeper keeper,
        RouteApplier routes,
        DnsHost resolver,
        ServiceServer services,
        FirewallApplier firewall,
        CancellationToken ct)
    {
        using var hold = await keeper.HoldAsync(ct).ConfigureAwait(false);
        var transaction = await drafts.BeginAsync(ct).ConfigureAwait(false);
        await using var release = transaction.ConfigureAwait(false);
        var held = await store.FindAsync(id, ct).ConfigureAwait(false);
        if (held is null)
        {
            return Refuse(404, "unknown-config", "the interface no longer exists");
        }
        if (request.ExpectedRevision is { } expected && expected != ConfigDraftStore.Revision(held))
        {
            return Refuse(409, "config-change-stale", "the interface changed after the draft was prepared");
        }
        var pending = await drafts.FindAsync(id, ct).ConfigureAwait(false);
        if (request.ExpectedDraftRevision is { } draftRevision)
        {
            if (pending is null || ConfigDraftStore.PayloadRevision(pending.Payload) != draftRevision)
            {
                return Refuse(409, "config-change-stale", "the pending interface change was replaced or cancelled");
            }
        }
        else if (pending is not null)
        {
            return Refuse(409, "config-change-pending", "confirm replacement of the pending interface change");
        }

        if (held.InboundAccess is not null && request.InboundAccess is null && request.Inbound is not null
            && AmneziaGeo.Server.Awg.Client.InboundName.Read(request.Inbound, held.Inbound) != held.Inbound)
        {
            return Refuse(400, "inbound-access-required", "change the structured access sources instead of the legacy inbound mode");
        }

        var draft = ConfigAnswers.Draft(request, held);
        if (ConfigRules.CheckReach(draft) is { } unreached)
        {
            return Refuse(StatusCodes.Status400BadRequest, unreached.Code, unreached.Message);
        }

        if (await RuleNaming.RefuseAsync(http, rules, RuleSide.Inbounds, held.Name, request.Rules, ct).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        if (await store.SubnetConflictAsync(draft, held, ct).ConfigureAwait(false) is { } overlap)
        {
            return Explain(overlap);
        }

        var impact = await changes.PreviewAsync(held, draft, ct).ConfigureAwait(false);
        if (impact.AddressFault is { } addressFault)
        {
            return Refuse(StatusCodes.Status409Conflict, addressFault.Code, addressFault.Message);
        }
        if (request.ExpectedClientsRevision is { } clientsRevision && clientsRevision != impact.ClientsRevision)
        {
            return Refuse(409, "config-change-stale", "the effective client configurations changed after the draft was prepared");
        }
        var previous = request.Keep == true ? await firewall.PlanAsync(ct).ConfigureAwait(false) : null;
        if (await services.CheckUdpAsync(ct, draft, id).ConfigureAwait(false) is { } udp)
        {
            return Refuse(409, udp.Error, udp.Message);
        }

        if (request.Defer)
        {
            if (ConfigRules.Check(draft) is { } invalid)
            {
                return Refuse(400, invalid.Code, invalid.Message);
            }
            await drafts.SaveAsync(held, System.Text.Json.JsonSerializer.Serialize(request with { Defer = false, ExpectedRevision = ConfigDraftStore.Revision(held), ExpectedClientsRevision = impact.ClientsRevision }), ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return Results.Ok(ConfigAnswers.Config(held, true));
        }

        var result = await store.ChangeAsync(id, draft, (previous, stop) => host.WithdrawAsync(previous.Name, stop), ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        await drafts.RemoveAsync(id, ct).ConfigureAwait(false);
        await RuleNaming.NameAsync(rules, RuleSide.Inbounds, result.Record!.Name, request.Rules, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        await services.PrepareUdpAsync(ct).ConfigureAwait(false);
        var raised = await RaiseAsync(store, clients, host, keeper, result.Record!, ct).ConfigureAwait(false);
        await routes.SettleAsync(ct).ConfigureAwait(false);
        await resolver.RebindAsync(ct).ConfigureAwait(false);
        var proxy = await ServicesAsync(store, services, id, ct).ConfigureAwait(false);
        await firewall.SettleAsync(previous, ct).ConfigureAwait(false);

        return Settled(raised, proxy, id, Results.Ok(ConfigAnswers.Config(result.Record!, true)));
    }

    // Holds the ports of an endpoint open in the firewall of the host at once; nothing but the flag changes, so the
    // interface stays as it is.
    private static async Task<IResult> OpenAsync(long id, ConfigStore store, FirewallApplier firewall, CancellationToken ct)
    {
        var result = await store.OpenedAsync(id, true, ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        var sync = await firewall.SettleAsync(ct).ConfigureAwait(false);

        return sync.IsDone
            ? Results.Ok(ConfigAnswers.Config(result.Record!, true))
            : Refuse(StatusCodes.Status409Conflict, "firewall-refused", sync.Message);
    }

    private static async Task<IResult> DefaultAsync(long id, ConfigStore store, CancellationToken ct)
    {
        var result = await store.DefaultAsync(id, ct).ConfigureAwait(false);

        return result.IsOk ? Results.Ok(ConfigAnswers.Config(result.Record!, true)) : Explain(result);
    }

    private static async Task<IResult> SwitchAsync(
        long id,
        ConfigSwitchRequest request,
        ConfigStore store,
        ClientStore clients,
        EndpointHost host,
        EndpointKeeper keeper,
        RouteApplier routes,
        DnsHost resolver,
        ServiceServer services,
        FirewallApplier firewall,
        CancellationToken ct)
    {
        if (request.On is not { } on)
        {
            return Refuse(StatusCodes.Status400BadRequest, "incomplete", "a switch needs the on field");
        }

        using var hold = await keeper.HoldAsync(ct).ConfigureAwait(false);
        if (on && await store.FindAsync(id, ct).ConfigureAwait(false) is { } held)
        {
            var requested = held with { IsEnabled = true };
            if (ConfigRules.CheckReach(requested) is { } unreached)
            {
                return Refuse(StatusCodes.Status400BadRequest, unreached.Code, unreached.Message);
            }

            if (await store.SubnetConflictAsync(requested, held, ct).ConfigureAwait(false) is { } overlap)
            {
                return Explain(overlap);
            }

            if (await services.CheckUdpAsync(ct, requested, id).ConfigureAwait(false) is { } udp)
            {
                return Refuse(409, udp.Error, udp.Message);
            }
        }

        var result = await store.SwitchAsync(id, on, ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        await services.PrepareUdpAsync(ct).ConfigureAwait(false);
        var raised = await RaiseAsync(store, clients, host, keeper, result.Record!, ct).ConfigureAwait(false);
        await routes.SettleAsync(ct).ConfigureAwait(false);
        await resolver.RebindAsync(ct).ConfigureAwait(false);
        var proxy = await ServicesAsync(store, services, id, ct).ConfigureAwait(false);
        await firewall.SettleAsync(ct).ConfigureAwait(false);

        return Settled(raised, proxy, id, Results.Ok(ConfigAnswers.Config(result.Record!, true)));
    }

    private static async Task<IResult> RemoveAsync(
        long id,
        ConfigStore store,
        ClientStore clients,
        EndpointHost host,
        EndpointKeeper keeper,
        RouteApplier routes,
        DnsHost resolver,
        ServiceServer services,
        FirewallApplier firewall,
        CancellationToken ct)
    {
        using var hold = await keeper.HoldAsync(ct).ConfigureAwait(false);
        var result = await store.RemoveAsync(id, (previous, stop) => host.WithdrawAsync(previous.Name, stop), ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        await FirewallAsync(store, clients, host, ct).ConfigureAwait(false);
        await routes.SettleAsync(ct).ConfigureAwait(false);
        await resolver.RebindAsync(ct).ConfigureAwait(false);
        await services.SettleAsync(ct).ConfigureAwait(false);
        await firewall.SettleAsync(ct).ConfigureAwait(false);

        return Results.NoContent();
    }

    private static async Task<IResult> ApplyAsync(
        long id,
        ConfigStore store,
        ClientStore clients,
        EndpointHost host,
        EndpointKeeper keeper,
        ServiceServer services,
        FirewallApplier firewall,
        CancellationToken ct)
    {
        using var hold = await keeper.HoldAsync(ct).ConfigureAwait(false);
        var result = await store.SynchronizeClientsAsync(id, ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }
        var found = result.Record!;

        await services.PrepareUdpAsync(ct).ConfigureAwait(false);
        var sync = await keeper.RaiseAsync(found, await clients.ListAsync(id, ct).ConfigureAwait(false), ct)
            .ConfigureAwait(false);
        await FirewallAsync(store, clients, host, ct).ConfigureAwait(false);
        await services.SettleAsync(ct).ConfigureAwait(false);
        await firewall.SettleAsync(ct).ConfigureAwait(false);

        return Results.Ok(new ConfigSyncResponse(sync.Name, sync.IsDone, sync.Message));
    }

    private static async Task<IResult> ApplyAllAsync(
        ConfigStore store,
        ClientStore clients,
        EndpointKeeper keeper,
        ServiceServer services,
        FirewallApplier firewall,
        CancellationToken ct)
    {
        using var hold = await keeper.HoldAsync(ct).ConfigureAwait(false);
        var result = await store.SynchronizeClientsAsync(null, ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }
        var found = await store.ListAsync(ct).ConfigureAwait(false);
        await services.PrepareUdpAsync(ct).ConfigureAwait(false);
        var done = await keeper.SyncAsync(found, await clients.ListAsync(ct).ConfigureAwait(false), ct)
            .ConfigureAwait(false);
        await services.SettleAsync(ct).ConfigureAwait(false);
        await firewall.SettleAsync(ct).ConfigureAwait(false);

        return Results.Ok(done.Select(sync => new ConfigSyncResponse(sync.Name, sync.IsDone, sync.Message)).ToArray());
    }

    private static async Task<EndpointSync> RaiseAsync(
        ConfigStore store,
        ClientStore clients,
        EndpointHost host,
        EndpointKeeper keeper,
        ServerConfig config,
        CancellationToken ct)
    {
        var sync = await keeper.RaiseAsync(config, await clients.ListAsync(config.Id, ct).ConfigureAwait(false), ct)
            .ConfigureAwait(false);
        if (!sync.IsDone && config.IsEnabled)
        {
            await host.WithdrawAsync(config.Name, ct).ConfigureAwait(false);
            await store.SwitchAsync(config.Id, false, ct).ConfigureAwait(false);
        }

        await FirewallAsync(store, clients, host, ct).ConfigureAwait(false);

        return sync;
    }

    // Serves the services of the endpoints and turns the websocket of an endpoint off when it stayed down, returning why.
    private static async Task<string> ServicesAsync(ConfigStore store, ServiceServer services, long id, CancellationToken ct)
    {
        var faults = await services.SettleAsync(ct).ConfigureAwait(false);
        if (!faults.TryGetValue(id, out var fault))
        {
            return string.Empty;
        }

        await store.WebSocketAsync(id, false, ct).ConfigureAwait(false);
        await services.SettleAsync(ct).ConfigureAwait(false);

        return fault;
    }

    private static async Task FirewallAsync(
        ConfigStore store,
        ClientStore clients,
        EndpointHost host,
        CancellationToken ct)
    {
        await AmneziaGeo.Server.Api.Clients.InboundAccessApplication.RequireAsync(store, clients, host, ct).ConfigureAwait(false);
    }

    private static bool Secrets(HttpContext context) =>
        context.Caller()?.Holds(Scopes.ManageInterfaces) == true;

    private static IResult Downed(EndpointSync sync, long id) => Results.Json(
        new ConfigRaiseFailure(sync.Fault, sync.Message, id),
        statusCode: StatusCodes.Status409Conflict);

    // Answers a change of an endpoint with the refusal of the host, the websocket that stayed down or what was done.
    private static IResult Settled(EndpointSync raised, string proxy, long id, IResult done)
    {
        if (!raised.IsDone)
        {
            return Downed(raised, id);
        }

        return proxy.Length > 0
            ? Results.Json(new ConfigRaiseFailure("websocket-down", proxy, id), statusCode: StatusCodes.Status409Conflict)
            : done;
    }

    private static ConfigResponse Describe(ServerConfig config, bool secrets, IReadOnlyList<ServerConfig> all) =>
        ConfigAnswers.Config(config, secrets) with { SubnetOverlap = ConfigSubnets.Conflict(config, all) };

    private static IResult Explain(ConfigResult result)
    {
        if (result.AddressConflict is { } addressConflict)
        {
            return Results.Conflict(new { error = result.Code, result.Message, conflict = addressConflict });
        }

        return result.Conflict is { } conflict
            ? Results.Json(new { error = result.Code, result.Message, conflict }, statusCode: Status(result.Outcome))
            : Refuse(Status(result.Outcome), result.Code, result.Message);
    }

    private static int Status(ConfigOutcome outcome) => outcome switch
    {
        ConfigOutcome.Unknown => StatusCodes.Status404NotFound,
        ConfigOutcome.NameTaken or ConfigOutcome.PortTaken or ConfigOutcome.AddressTaken or ConfigOutcome.SubnetOverlap => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status400BadRequest,
    };

    private static IResult Refuse(int status, string error, string message) =>
        Results.Json(new { error, message, field = error is "port-busy" or "udp-identity-taken" ? "listenPort" : "" }, statusCode: status);
}
