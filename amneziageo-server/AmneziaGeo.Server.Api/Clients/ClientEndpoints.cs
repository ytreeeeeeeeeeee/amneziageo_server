using AmneziaGeo.Server.Core.Tls;
using System.Net;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Api.Dns;
using AmneziaGeo.Server.Api.Rules;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Subscriptions;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Traffic;

namespace AmneziaGeo.Server.Api.Clients;

/// <summary>
/// The routes the clients of the endpoints are managed through.
/// </summary>
public static partial class ClientEndpoints
{
    /// <summary>
    /// Maps the client management routes.
    /// </summary>
    public static IEndpointRouteBuilder MapClients(this IEndpointRouteBuilder routes)
    {
        var reading = routes.MapGroup("/api/clients").RequireScope(Scopes.ReadState);
        reading.MapGet("/", ListAsync);
        reading.MapGet("/{id:long}", FindAsync);
        reading.MapGet("/{id:long}/info", InfoAsync);
        reading.MapGet("/{id:long}/statistics", StatisticsAsync).RequireScope(Scopes.ManageAccess);

        var writing = routes.MapGroup("/api/clients").RequireScope(Scopes.ManageClients);
        writing.AddEndpointFilter(InboundAccessApplication.CheckAsync);
        writing.MapGet("/draft", DraftAsync);
        writing.MapGet("/{id:long}/config", TextAsync);
        var changing = writing.MapGroup(string.Empty).NotifyPeers("amnezia", "subscriptions").AddEndpointFilter(async (context, next) =>
        {
            var host = context.HttpContext.RequestServices.GetRequiredService<EndpointKeeper>();
            using var hold = await host.HoldAsync(context.HttpContext.RequestAborted).ConfigureAwait(false);

            return await next(context).ConfigureAwait(false);
        });
        changing.MapPost("/", AddAsync).Recheck(ServiceChecks.Resolver);
        changing.MapPost("/apply", ApplyAsync).Recheck(ServiceChecks.Resolver);
        changing.MapPost("/import", ImportAsync);
        changing.MapPost("/switch", SwitchAllAsync).Recheck(ServiceChecks.Resolver);
        changing.MapPost("/remove", RemoveAllAsync).Recheck(ServiceChecks.Resolver);
        changing.MapPut("/{id:long}", ChangeAsync).Recheck(ServiceChecks.Resolver);
        changing.MapPost("/{id:long}/limits/reset", ResetLimitsAsync);
        changing.MapPost("/{id:long}/traffic/reset", ResetTrafficAsync);
        changing.MapPost("/{id:long}/switch", SwitchAsync).Recheck(ServiceChecks.Resolver);
        changing.MapDelete("/{id:long}", RemoveAsync).Recheck(ServiceChecks.Resolver);

        return routes;
    }

    private static async Task<IResult> ListAsync(
        long? config,
        HttpContext context,
        ConfigStore configs,
        ClientStore store,
        ClientHost host,
        ClientGuard guard,
        TrafficLedger ledger,
        ClientSignals signals,
        CancellationToken ct)
    {
        var selected = config.HasValue ? await configs.FindAsync(config.Value, ct).ConfigureAwait(false) : null;
        if (config.HasValue && selected is null)
        {
            var empty = Array.Empty<ClientResponse>();
            return Results.Ok(empty);
        }

        var endpoints = selected is null ? await configs.ListAsync(ct).ConfigureAwait(false) : new[] { selected };
        var clients = config.HasValue
            ? await store.ListAsync(config.Value, ct).ConfigureAwait(false)
            : await store.ListAsync(ct).ConfigureAwait(false);
        var grouped = clients.GroupBy(client => client.ConfigId)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var secrets = Secrets(context);
        var answers = new List<ClientResponse>(clients.Count);
        foreach (var endpoint in endpoints)
        {
            if (!grouped.TryGetValue(endpoint.Id, out var mine))
            {
                continue;
            }

            var states = host.States(endpoint, mine);
            for (var index = 0; index < mine.Length; index++)
            {
                var client = mine[index];
                var seen = Seen(states[index], endpoint, client, guard);
                var cut = guard.Cut(endpoint.Name, client.PublicKey);
                var traffic = ledger.Of(client);
                var response = ClientAnswers.Client(client, endpoint.Name, seen, secrets, cut, traffic);
                var announced = Told(response, signals);
                answers.Add(announced);
            }
        }

        return Results.Ok(answers);
    }

    private static async Task<IResult> FindAsync(
        long id,
        HttpContext context,
        ConfigStore configs,
        ClientStore store,
        ClientHost host,
        ClientGuard guard,
        TrafficLedger ledger,
        ClientSignals signals,
        CancellationToken ct)
    {
        var client = await store.FindAsync(id, ct).ConfigureAwait(false);
        if (client is null)
        {
            return Refuse(StatusCodes.Status404NotFound, "unknown-client", $"there is no client under the number {id}");
        }

        var endpoint = await configs.FindAsync(client.ConfigId, ct).ConfigureAwait(false);

        return Results.Ok(Told(Answer(client, endpoint, host, guard, ledger, Secrets(context)), signals));
    }

    private static async Task<IResult> ResetTrafficAsync(long id, ClientMeter meter, CancellationToken ct)
    {
        return await meter.ResetTrafficAsync(id, ct).ConfigureAwait(false)
            ? Results.NoContent()
            : Refuse(StatusCodes.Status404NotFound, "unknown-client", $"there is no client under the number {id}");
    }

    private static async Task<IResult> ResetLimitsAsync(
        long id,
        HttpContext context,
        ConfigStore configs,
        ClientStore store,
        ClientHost host,
        ClientGuard guard,
        TrafficLedger ledger,
        ClientMeter meter,
        ClientSignals signals,
        CancellationToken ct)
    {
        var client = await store.FindAsync(id, ct).ConfigureAwait(false);
        if (client is null)
        {
            return Refuse(StatusCodes.Status404NotFound, "unknown-client", $"there is no client under the number {id}");
        }

        if (!await meter.ResetAsync(id, ct).ConfigureAwait(false))
        {
            return Refuse(StatusCodes.Status400BadRequest, "client-quota-unavailable", "the client has no active traffic quota");
        }

        if (ledger.Of(client).Limits is { Applied: false, Error.Length: > 0 } limits)
        {
            return Refuse(StatusCodes.Status409Conflict, "client-limits-not-applied", limits.Error);
        }

        var endpoint = await configs.FindAsync(client.ConfigId, ct).ConfigureAwait(false);
        return Results.Ok(Told(Answer(client, endpoint, host, guard, ledger, Secrets(context)), signals));
    }

    private static async Task<IResult> DraftAsync(
        long? config,
        string? name,
        ConfigStore configs,
        ClientStore store,
        CancellationToken ct)
    {
        var endpoint = config is null
            ? ClientDefaults.Endpoint(
                await configs.ListAsync(ct).ConfigureAwait(false),
                await store.ListAsync(ct).ConfigureAwait(false))
            : await configs.FindAsync(config.Value, ct).ConfigureAwait(false);
        if (config is not null && endpoint is null)
        {
            return Missing(config.Value);
        }

        var wanted = string.IsNullOrWhiteSpace(name) ? "client" : name.Trim();
        var free = await store.FreeNameAsync(wanted, ct).ConfigureAwait(false);
        var address = await FreeAddressAsync(endpoint, store, ct).ConfigureAwait(false);
        var fresh = ClientDefaults.Fresh(endpoint?.Id ?? 0, free) with { Address = address };

        return Results.Ok(ClientAnswers.Client(
            fresh,
            endpoint?.Name ?? string.Empty,
            ClientState.Missing(fresh),
            true,
            [],
            ClientTraffic.None));
    }

    // Puts a client that names no endpoint on the default one.
    private static async Task<TunnelClient> PlacedAsync(TunnelClient draft, ConfigStore configs, CancellationToken ct) =>
        draft.ConfigId == 0 && ClientDefaults.Default(await configs.ListAsync(ct).ConfigureAwait(false)) is { } endpoint
            ? draft with { ConfigId = endpoint.Id }
            : draft;

    private static async Task<TunnelClient?> FilledAsync(TunnelClient draft, ConfigStore configs, CancellationToken ct)
    {
        if (draft.Address.Count > 0 && draft.PublicKey.Length > 0)
        {
            return draft;
        }

        return await configs.FindAsync(draft.ConfigId, ct).ConfigureAwait(false) is null
            ? null
            : ClientDefaults.Keyed(draft);
    }

    private static async Task<IReadOnlyList<string>> FreeAddressAsync(
        ServerConfig? endpoint,
        ClientStore store,
        CancellationToken ct)
    {
        if (endpoint is null)
        {
            return [];
        }

        var taken = await store.AddressesAsync(endpoint.Id, ct).ConfigureAwait(false);

        return ClientPool.Free(endpoint.Address, [.. taken, .. endpoint.Address]);
    }

    private static async Task<IResult> TextAsync(
        long id,
        HttpContext context,
        ConfigStore configs,
        ClientStore store,
        TemplateStore templates,
        DnsStore dns,
        DnsState resolver,
        DnsHolders holders,
        SubscriptionState subscriptions,
        PanelSettings panel,
        PanelStore panels,
        WebOptions options,
        SubscriptionCertificates certificates,
        CancellationToken ct)
    {
        var client = await store.FindAsync(id, ct).ConfigureAwait(false);
        if (client is null)
        {
            return Refuse(StatusCodes.Status404NotFound, "unknown-client", $"there is no client under the number {id}");
        }

        var endpoint = await configs.FindAsync(client.ConfigId, ct).ConfigureAwait(false);
        if (endpoint is null)
        {
            return Missing(client.ConfigId);
        }

        var template = await templates.EffectiveAsync(client.TemplateId, ct).ConfigureAwait(false);

        var held = await dns.ReadAsync(ct).ConfigureAwait(false);
        var names = DnsHandout.For(endpoint, resolver.Handing ?? held with { IsEnabled = false }, resolver.KeptOut);
        var picked = DnsHandout.For(endpoint, resolver.Chosen ?? held, resolver.KeptOut);
        long[] handed = [client.Id];
        await (ClientText.Dns(endpoint, client, template, names, picked, held.Files).IsPanel
            ? holders.HandedAsync(store, handed, [], ct)
            : holders.HandedAsync(store, [], handed, ct)).ConfigureAwait(false);
        var settings = await panels.ReadAsync(ct).ConfigureAwait(false);
        var naming = settings.NameTemplate;
        var host = context.Request.Host.Host;
        var address = SubscriptionAnswer.Address(
            subscriptions.Current,
            panel,
            Listening.Chain(options, panel).Length > 0,
            context.Request.Host.Host,
            endpoint,
            client.PrivateKey.Length > 0 ? client.SubscriptionId : string.Empty,
            context.RequestServices.GetService<CertificateSelection>());
        var carried = certificates.Of(address);
        var asked = Asked(context, certificates, Listening.Chain(options, panel));
        var proxyStore = context.RequestServices.GetRequiredService<TransportProxyStore>();
        var configuredProxies = await proxyStore.ListAsync(ct).ConfigureAwait(false);
        var runtime = context.RequestServices.GetService<AmneziaGeo.Server.Api.Services.ServiceServer>();
        var selectedFiles = runtime is null ? null
            : await runtime.CertificateFilesAsync(ConfigServices.Port(endpoint), ct).ConfigureAwait(false);
        var servicesTls = runtime is not null && selectedFiles is null ? null
            : AmneziaGeo.Server.Api.Services.ServiceTrust.Of(endpoint, options, runtime is null ? panel : settings, publicName: host,
                subscription: subscriptions.Current, proxies: context.RequestServices.GetService<AmneziaGeo.Server.Api.Proxies.ProxyCertificates>(),
                configured: configuredProxies, selectedFiles: selectedFiles,
                selection: context.RequestServices.GetService<CertificateSelection>());

        var proxyList = await AmneziaGeo.Server.Api.Services.ProxyOffer.ConfigAsync(
            context.RequestServices, endpoint, client, template, host, ct).ConfigureAwait(false);
        var updateSources = await AmneziaGeo.Server.Api.Services.UpdatesOffer.ConfigAsync(
            context.RequestServices, panel, host, [endpoint], client, ct).ConfigureAwait(false);
        return Results.Ok(new ClientConfigResponse(
            ClientText.FileName(endpoint, client, naming, host),
            ClientText.Text(endpoint, client, template, names, picked, held.Files, servicesTls, proxyList, updateSources),
            ClientLink.Link(endpoint, client, template, names, ClientText.Title(endpoint, client, naming, host), picked, held.Files, servicesTls, proxyList, updateSources),
            address,
            Miss(subscriptions.Current, client),
            carried.Fault,
            carried.Detail,
            asked.Fault,
            asked.Detail,
            ClientWireLink.Link(endpoint, client, template, ClientText.Title(endpoint, client, naming, host))));
    }

    // What keeps the certificate of the panel from being taken at the host it was asked at; nothing over the loopback.
    private static CertificateVerdict Asked(HttpContext context, SubscriptionCertificates certificates, string chain)
    {
        if (context.Connection.RemoteIpAddress is { } caller && IPAddress.IsLoopback(caller))
        {
            return CertificateVerdict.Good;
        }

        return context.Request.IsHttps
            ? certificates.OfChain(chain, context.Request.Host.Host)
            : new CertificateVerdict(CertificateCheck.Missing, string.Empty);
    }

    private static string Miss(SubscriptionSettings settings, TunnelClient client) => settings switch
    {
        { IsEnabled: false } => "off",
        _ when client.SubscriptionId.Length == 0 => "no-id",
        _ when client.PrivateKey.Length == 0 => "no-key",
        _ => string.Empty,
    };

    private static async Task<IResult> AddAsync(
        ClientRequest request,
        HttpContext http,
        ConfigStore configs,
        ClientStore store,
        RouteStore rules,
        ClientHost host,
        EndpointHost endpoints,
        ClientGuard guard,
        TrafficLedger ledger,
        RouteApplier routes,
        CancellationToken ct)
    {
        var draft = await PlacedAsync(ClientAnswers.Draft(request, null), configs, ct).ConfigureAwait(false);
        if (await FilledAsync(draft, configs, ct).ConfigureAwait(false) is not { } settled)
        {
            return Missing(draft.ConfigId);
        }

        var listed = await RuleNaming.AddedAsync(rules, RuleSide.Clients, settled.Name, request.Rules, ct).ConfigureAwait(false);
        if (await RuleNaming.RefuseAsync(http, rules, RuleSide.Clients, settled.Name, listed, ct).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        if (await TemplateEndpoints.ProxyRefusalAsync(settled.ProxyIds, null, http.RequestServices, ct).ConfigureAwait(false) is { } security)
        {
            return security;
        }

        var result = await store.AddAsync(settled, ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        http.Items[InboundAccessApplication.CreatedId] = result.Record!.Id;
        var endpoint = await SettleAsync(result.Record!.ConfigId, [], configs, store, host, endpoints, ct)
            .ConfigureAwait(false);

        var rulesChanged = await RuleNaming.NameAsync(rules, RuleSide.Clients, result.Record.Name, listed, ct).ConfigureAwait(false);
        await routes.FollowClientsAsync(ct, rulesChanged).ConfigureAwait(false);

        return Results.Created(
            $"/api/clients/{result.Record.Id}",
            Answer(result.Record, endpoint, host, guard, ledger, true));
    }

    private static async Task<IResult> ChangeAsync(
        long id,
        ClientRequest request,
        HttpContext http,
        ConfigStore configs,
        ClientStore store,
        RouteStore rules,
        ClientHost host,
        EndpointHost endpoints,
        ClientGuard guard,
        TrafficLedger ledger,
        RouteApplier routes,
        ClientSignals signals,
        ClientMeter meter,
        CancellationToken ct)
    {
        var held = await store.FindAsync(id, ct).ConfigureAwait(false);
        if (held is null)
        {
            return Refuse(StatusCodes.Status404NotFound, "unknown-client", $"there is no client under the number {id}");
        }

        if (held.InboundAccess is not null && request.InboundAccess is null && request.Inbound is not null
            && InboundName.Read(request.Inbound, held.Inbound) != held.Inbound)
        {
            return Refuse(400, "inbound-access-required", "change the structured access sources instead of the legacy inbound mode");
        }

        if (await RuleNaming.RefuseAsync(http, rules, RuleSide.Clients, held.Name, request.Rules, ct).ConfigureAwait(false) is { } refused)
        {
            return refused;
        }

        var draft = ClientAnswers.Draft(request, held);
        if (request.ProxyIdsSpecified
            && await TemplateEndpoints.ProxyRefusalAsync(draft.ProxyIds, held.ProxyIds, http.RequestServices, ct).ConfigureAwait(false) is { } security)
        {
            return security;
        }

        if (draft.ConfigId != held.ConfigId)
        {
            await meter.MeasureAsync(ct).ConfigureAwait(false);
        }

        if (held.IsEnabled && request.IsEnabled is false && draft.ConfigId == held.ConfigId)
        {
            await signals.SendAsync([held], await configs.ListAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        }

        var result = await store.ChangeAsync(id, draft, ct, expectedConfigId: held.ConfigId, replaceProxyIds: request.ProxyIdsSpecified).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        var saved = result.Record!;
        if (saved.IsEnabled)
        {
            signals.Forget(id);
        }

        if (saved.ConfigId != held.ConfigId)
        {
            ct = CancellationToken.None;
        }

        var (endpoint, fault) = saved.ConfigId == held.ConfigId
            ? (await SettleAsync(saved.ConfigId, saved.PublicKey == held.PublicKey ? [] : [held.PublicKey],
                configs, store, host, endpoints, ct).ConfigureAwait(false), (IResult?)null)
            : await MoveAsync(held, saved, configs, store, host, endpoints, ct).ConfigureAwait(false);
        if (fault is not null)
        {
            await routes.FollowClientsAsync(ct).ConfigureAwait(false);
            return fault;
        }

        var rulesChanged = await RuleNaming.NameAsync(rules, RuleSide.Clients, saved.Name, request.Rules, ct).ConfigureAwait(false);
        await routes.FollowClientsAsync(ct, rulesChanged).ConfigureAwait(false);

        return Results.Ok(Told(Answer(saved, endpoint, host, guard, ledger, true), signals));
    }

    private static async Task<(ServerConfig? Config, IResult? Fault)> MoveAsync(
        TunnelClient before,
        TunnelClient moved,
        ConfigStore configs,
        ClientStore store,
        ClientHost host,
        EndpointHost endpoints,
        CancellationToken ct)
    {
        var from = await configs.FindAsync(before.ConfigId, ct).ConfigureAwait(false);
        var to = await configs.FindAsync(moved.ConfigId, ct).ConfigureAwait(false);
        var taken = await PutAsync(from, before.PublicKey).ConfigureAwait(false);
        var laid = taken.IsDone ? await PutAsync(to, moved.PublicKey).ConfigureAwait(false) : taken;
        var message = laid.Message;
        if (laid.IsDone)
        {
            var firewall = await FirewallAsync(configs, store, endpoints, ct).ConfigureAwait(false);
            if (firewall.IsDone)
            {
                return (to, null);
            }

            message = firewall.Message;
        }

        var restored = await store.RestoreMoveAsync(before, moved, ct).ConfigureAwait(false);
        var target = await PutAsync(to, moved.PublicKey).ConfigureAwait(false);
        var source = await PutAsync(from, before.PublicKey).ConfigureAwait(false);
        var guard = await FirewallAsync(configs, store, endpoints, ct).ConfigureAwait(false);
        var recovered = restored.IsOk && target.IsDone && source.IsDone && guard.IsDone;
        var detail = string.Join(" ", new[] { message, restored.Message, target.Message, source.Message, guard.Message }
            .Where(text => text.Length > 0).Distinct(StringComparer.Ordinal));
        return (null, Refuse(StatusCodes.Status409Conflict, recovered ? "client-move-refused" : "client-move-recovery", detail));

        async Task<ClientSync> PutAsync(ServerConfig? config, string key)
        {
            if (config is null)
            {
                return new ClientSync(false, "an interface used by the transfer no longer exists");
            }

            var clients = await store.ListAsync(config.Id, ct).ConfigureAwait(false);
            var gone = clients.Any(client => client.PublicKey == key) ? Array.Empty<string>() : [key];
            return await host.SyncAsync(config, clients, gone, ct, allowDisabled: true).ConfigureAwait(false);
        }
    }

    private static async Task<IResult> SwitchAsync(
        long id,
        ClientSwitchRequest request,
        ConfigStore configs,
        ClientStore store,
        ClientHost host,
        EndpointHost endpoints,
        ClientGuard guard,
        TrafficLedger ledger,
        ClientSignals signals,
        RouteApplier routes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.On is not { } on)
        {
            return Refuse(StatusCodes.Status400BadRequest, "incomplete", "a switch needs the on field");
        }

        if (!on)
        {
            await SignalAsync([id], configs, store, signals, ct).ConfigureAwait(false);
        }

        var result = await store.SwitchAsync(id, on, ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        if (on)
        {
            signals.Forget(id);
        }

        var endpoint = await SettleAsync(result.Record!.ConfigId, [], configs, store, host, endpoints, ct)
            .ConfigureAwait(false);

        await routes.FollowClientsAsync(ct).ConfigureAwait(false);

        return Results.Ok(Told(Answer(result.Record, endpoint, host, guard, ledger, true), signals));
    }

    private static async Task<IResult> RemoveAsync(
        long id,
        ConfigStore configs,
        ClientStore store,
        RouteStore rules,
        ClientHost host,
        EndpointHost endpoints,
        RouteApplier routes,
        ClientSignals signals,
        CancellationToken ct)
    {
        var before = await rules.TableAsync(ct).ConfigureAwait(false);
        var result = await store.RemoveAsync(id, ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        signals.Forget(id);

        await SettleAsync(result.Record!.ConfigId, [result.Record.PublicKey], configs, store, host, endpoints, ct)
            .ConfigureAwait(false);

        await routes.FollowClientsAsync(ct, RuleNaming.Names(before, RuleSide.Clients, [result.Record.Name])).ConfigureAwait(false);

        return Results.NoContent();
    }

    private static async Task<IResult> SwitchAllAsync(
        ClientBatchRequest request,
        ConfigStore configs,
        ClientStore store,
        ClientHost host,
        EndpointHost endpoints,
        ClientSignals signals,
        RouteApplier routes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Ids is not { Count: > 0 } ids || request.On is not { } on)
        {
            return Refuse(StatusCodes.Status400BadRequest, "incomplete", "a switch of many clients needs the ids and the on field");
        }

        if (!on)
        {
            await SignalAsync(ids, configs, store, signals, ct).ConfigureAwait(false);
        }

        var batch = await store.SwitchAllAsync(ids, on, ct).ConfigureAwait(false);
        if (on)
        {
            foreach (var client in batch.Done)
            {
                signals.Forget(client.Id);
            }
        }

        var unsynced = await SettleAllAsync(batch.Done, [], configs, store, host, endpoints, ct).ConfigureAwait(false);

        if (batch.Done.Count > 0)
        {
            await routes.FollowClientsAsync(ct).ConfigureAwait(false);
        }

        return Results.Ok(new ClientBatchBody([.. batch.Done.Select(client => client.Id)], batch.Failed, unsynced));
    }

    private static async Task<IResult> RemoveAllAsync(
        ClientBatchRequest request,
        ConfigStore configs,
        ClientStore store,
        RouteStore rules,
        ClientHost host,
        EndpointHost endpoints,
        RouteApplier routes,
        ClientSignals signals,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Ids is not { Count: > 0 } ids)
        {
            return Refuse(StatusCodes.Status400BadRequest, "incomplete", "a removal of many clients needs the ids");
        }

        var before = await rules.TableAsync(ct).ConfigureAwait(false);
        var batch = await store.RemoveAllAsync(ids, ct).ConfigureAwait(false);
        foreach (var client in batch.Done)
        {
            signals.Forget(client.Id);
        }

        var unsynced = await SettleAllAsync(batch.Done, batch.Done, configs, store, host, endpoints, ct).ConfigureAwait(false);
        if (batch.Done.Count > 0)
        {
            var rulesChanged = RuleNaming.Names(before, RuleSide.Clients, batch.Done.Select(client => client.Name));
            await routes.FollowClientsAsync(ct, rulesChanged).ConfigureAwait(false);
        }

        return Results.Ok(new ClientBatchBody([.. batch.Done.Select(client => client.Id)], batch.Failed, unsynced));
    }

    private static async Task<IResult> ImportAsync(
        ClientImportRequest request,
        ConfigStore configs,
        ClientStore store,
        ClientHost host,
        EndpointHost endpoints,
        RouteApplier routes,
        CancellationToken ct)
    {
        var endpoint = await configs.FindAsync(request.ConfigId, ct).ConfigureAwait(false);
        if (endpoint is null)
        {
            return Refuse(StatusCodes.Status404NotFound, "unknown-config", $"there is no endpoint under the number {request.ConfigId}");
        }

        var read = ClientImport.Read(request.Text, endpoint.Name, endpoint.Id, request.Prefix);
        if (read.Fault is not null)
        {
            return Refuse(StatusCodes.Status400BadRequest, read.Fault.Code, read.Fault.Message);
        }

        var report = await store.ImportAllAsync(read.Clients, ct).ConfigureAwait(false);
        await SettleAsync(endpoint.Id, [], configs, store, host, endpoints, ct).ConfigureAwait(false);

        await routes.FollowClientsAsync(ct).ConfigureAwait(false);

        return Results.Ok(report);
    }

    private static async Task<IResult> ApplyAsync(
        ConfigStore configs,
        ClientStore store,
        ClientHost host,
        EndpointHost endpoints,
        CancellationToken ct)
    {
        var found = await configs.ListAsync(ct).ConfigureAwait(false);
        var answers = new List<ClientApplyBody>(found.Count);
        foreach (var endpoint in found)
        {
            var clients = await store.ListAsync(endpoint.Id, ct).ConfigureAwait(false);
            var sync = await host.SyncAsync(endpoint, clients, [], ct).ConfigureAwait(false);
            answers.Add(new ClientApplyBody(
                endpoint.Name,
                sync.IsDone,
                clients.Count(client => client.IsEnabled),
                host.Stale(endpoint, clients),
                sync.Message));
        }

        await InboundAccessApplication.RequireAsync(configs, store, endpoints, ct).ConfigureAwait(false);

        return Results.Ok(answers);
    }

    private static async Task<ServerConfig?> SettleAsync(
        long configId,
        IReadOnlyList<string> gone,
        ConfigStore configs,
        ClientStore store,
        ClientHost host,
        EndpointHost endpoints,
        CancellationToken ct)
    {
        var endpoint = await configs.FindAsync(configId, ct).ConfigureAwait(false);
        if (endpoint is null)
        {
            return null;
        }

        var clients = await store.ListAsync(configId, ct).ConfigureAwait(false);
        await host.SyncAsync(endpoint, clients, gone, ct).ConfigureAwait(false);
        await InboundAccessApplication.RequireAsync(configs, store, endpoints, ct).ConfigureAwait(false);

        return endpoint;
    }

    private static async Task<IReadOnlyList<ClientSyncFault>> SettleAllAsync(
        IReadOnlyList<TunnelClient> touched,
        IReadOnlyList<TunnelClient> removed,
        ConfigStore configs,
        ClientStore store,
        ClientHost host,
        EndpointHost endpoints,
        CancellationToken ct)
    {
        var unsynced = new List<ClientSyncFault>();
        foreach (var configId in touched.Select(client => client.ConfigId).Distinct())
        {
            var endpoint = await configs.FindAsync(configId, ct).ConfigureAwait(false);
            if (endpoint is null)
            {
                continue;
            }

            var clients = await store.ListAsync(configId, ct).ConfigureAwait(false);
            var gone = removed
                .Where(client => client.ConfigId == configId)
                .Select(client => client.PublicKey)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var sync = await host.SyncAsync(endpoint, clients, gone, ct).ConfigureAwait(false);
            if (!sync.IsDone)
            {
                unsynced.Add(new ClientSyncFault(endpoint.Name, sync.Message));
            }
        }

        if (touched.Count > 0)
        {
            await InboundAccessApplication.RequireAsync(configs, store, endpoints, ct).ConfigureAwait(false);
        }

        return unsynced;
    }

    private static async Task<EndpointSync> FirewallAsync(
        ConfigStore configs,
        ClientStore store,
        EndpointHost endpoints,
        CancellationToken ct)
    {
        return await endpoints.FirewallAsync(
            await configs.ListAsync(ct).ConfigureAwait(false),
            await store.ListAsync(ct).ConfigureAwait(false),
            ct).ConfigureAwait(false);
    }

    private static ClientResponse Answer(
        TunnelClient client,
        ServerConfig? endpoint,
        ClientHost host,
        ClientGuard guard,
        TrafficLedger ledger,
        bool secrets)
    {
        var state = endpoint is null
            ? ClientState.Missing(client)
            : Seen(host.States(endpoint, [client])[0], endpoint, client, guard);
        var cut = endpoint is null ? Array.Empty<string>() : guard.Cut(endpoint.Name, client.PublicKey);

        return ClientAnswers.Client(client, endpoint?.Name ?? string.Empty, state, secrets, cut, ledger.Of(client));
    }

    // Tells the applications of the clients that are about to be turned off to take their tunnels down.
    private static async Task SignalAsync(
        IReadOnlyList<long> ids,
        ConfigStore configs,
        ClientStore store,
        ClientSignals signals,
        CancellationToken ct)
    {
        var unique = ids.Distinct().ToArray();
        var clients = await store.ByIdsAsync(unique, ct).ConfigureAwait(false);
        var held = new List<TunnelClient>(clients.Count);
        foreach (var id in unique)
        {
            if (clients.TryGetValue(id, out var client) && client.IsEnabled)
            {
                held.Add(client);
            }
        }

        if (held.Count > 0)
        {
            var endpoints = await configs.ListAsync(ct).ConfigureAwait(false);
            await signals.SendAsync(held, endpoints, ct).ConfigureAwait(false);
        }
    }

    // Names the signal a client that is off did not take.
    private static ClientResponse Told(ClientResponse client, ClientSignals signals) =>
        !client.IsEnabled && signals.Missed(client.Id) is { } missed
            ? client with { Signal = new ClientSignalBody(missed.At, missed.Error, missed.Message) }
            : client;

    private static ClientState Seen(ClientState state, ServerConfig endpoint, TunnelClient client, ClientGuard guard) =>
        guard.Online(endpoint, client.PublicKey) is { } online ? state with { IsOnline = online } : state;

    private static bool Secrets(HttpContext context) => context.Caller()?.Holds(Scopes.ManageClients) == true;

    private static IResult Missing(long id) =>
        Refuse(StatusCodes.Status404NotFound, "unknown-config", $"there is no endpoint under the number {id}");

    private static IResult Explain(ClientResult result) => result.AddressConflict is { } conflict
        ? Results.Conflict(new { error = result.Code, result.Message, conflict })
        : Refuse(Status(result.Outcome), result.Code, result.Message);

    private static int Status(ClientOutcome outcome) => outcome switch
    {
        ClientOutcome.Unknown or ClientOutcome.UnknownConfig => StatusCodes.Status404NotFound,
        ClientOutcome.NameTaken or ClientOutcome.KeyTaken or ClientOutcome.AddressTaken or ClientOutcome.Changed => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status400BadRequest,
    };

    private static IResult Refuse(int status, string error, string message) =>
        Results.Json(new Failure(error, message), statusCode: status);
}
