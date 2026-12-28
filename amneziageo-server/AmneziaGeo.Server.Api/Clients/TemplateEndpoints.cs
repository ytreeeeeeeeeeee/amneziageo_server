using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Api.Rules;
using AmneziaGeo.Server.Api.Proxies;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Template;

namespace AmneziaGeo.Server.Api.Clients;

/// <summary>
/// The routes the client templates are managed through.
/// </summary>
public static class TemplateEndpoints
{
    /// <summary>
    /// Maps the client template routes.
    /// </summary>
    public static IEndpointRouteBuilder MapTemplates(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        Map(routes, "/api/templates");
        Map(routes, "/api/templates/clients");

        return routes;
    }

    private static void Map(IEndpointRouteBuilder routes, string prefix)
    {
        var reading = routes.MapGroup(prefix).RequireScope(Scopes.ReadState);
        reading.MapGet("/", ListAsync);
        reading.MapGet("/defaults", DefaultsAsync);
        reading.MapGet("/default", DefaultAsync);
        reading.MapGet("/{id:long}", FindAsync);

        var writing = routes.MapGroup(prefix).RequireScope(Scopes.ManageClients);
        writing.MapPost("/", AddAsync).Recheck(ServiceChecks.Resolver).NotifyPeers("amnezia", "subscriptions");
        writing.MapPost("/preview", PreviewAsync);
        writing.MapPut("/{id:long}", ChangeAsync).Recheck(ServiceChecks.Resolver).NotifyPeers("amnezia", "subscriptions");
        writing.MapPut("/default/clients", FreeAsync).Recheck(ServiceChecks.Resolver).NotifyPeers("amnezia", "subscriptions");
        writing.MapPut("/default", ChangeDefaultAsync).Recheck(ServiceChecks.Resolver).NotifyPeers("amnezia", "subscriptions");
        writing.MapPost("/default/reset", ResetDefaultAsync).Recheck(ServiceChecks.Resolver).NotifyPeers("amnezia", "subscriptions");
        writing.MapPost("/default/refresh", RefreshDefaultAsync).Recheck(ServiceChecks.Resolver).NotifyPeers("amnezia", "subscriptions");
        writing.MapPost("/{id:long}/refresh", RefreshAsync).Recheck(ServiceChecks.Resolver).NotifyPeers("amnezia", "subscriptions");
        writing.MapDelete("/{id:long}", RemoveAsync).Recheck(ServiceChecks.Resolver).NotifyPeers("amnezia", "subscriptions");
    }

    private static async Task<IResult> ListAsync(TemplateStore store, CancellationToken ct)
    {
        var found = await store.ListAsync(ct).ConfigureAwait(false);
        var members = await store.MembersAsync(ct).ConfigureAwait(false);

        return Results.Ok(found.Select(one => TemplateAnswers.Template(one, Of(members, one.Id))).ToArray());
    }

    private static async Task<IResult> FindAsync(long id, TemplateStore store, CancellationToken ct)
    {
        var found = await store.FindAsync(id, ct).ConfigureAwait(false);
        if (found is null)
        {
            return Missing(id);
        }

        var members = await store.MembersAsync(ct).ConfigureAwait(false);

        return Results.Ok(TemplateAnswers.Template(found, Of(members, found.Id)));
    }

    private static async Task<IResult> DefaultsAsync(ConfigStore configs, TemplateStore store, CancellationToken ct)
    {
        var found = await configs.ListAsync(ct).ConfigureAwait(false);
        var plain = await store.PlainAsync(ct).ConfigureAwait(false);

        return Results.Ok(TemplateAnswers.Defaults(found.SelectMany(config => config.Address), plain));
    }

    private static async Task<IResult> DefaultAsync(TemplateStore store, CancellationToken ct) =>
        Results.Ok(TemplateAnswers.Template(await store.DefaultAsync(ct).ConfigureAwait(false),
            await store.PlainAsync(ct).ConfigureAwait(false)));

    private static async Task<IResult> ChangeDefaultAsync(
        TemplateRequest request, HttpContext context, TemplateStore store,
        TemplateRefresher refresher, RouteApplier routes, CancellationToken ct)
    {
        if (request.Name is not null && request.Name != TemplateDefaults.Name)
        {
            return Refuse(StatusCodes.Status400BadRequest, "default-name-fixed", "the default template name is fixed");
        }

        var held = await store.DefaultAsync(ct).ConfigureAwait(false);
        var draft = TemplateAnswers.Change(request with { Name = TemplateDefaults.Name }, held);
        if (await ProxyRefusalAsync(draft.ProxyIds, held.ProxyIds, context.RequestServices, ct).ConfigureAwait(false) is { } security)
        {
            return security;
        }

        if (await store.RefuseDefaultAsync(draft, ct).ConfigureAwait(false) is { } refusal)
        {
            return Explain(refusal);
        }

        var full = await refresher.ResolveAsync(draft, ct).ConfigureAwait(false);
        var result = await store.ChangeDefaultAsync(full, TemplateAnswers.Members(request), ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        await routes.FollowStandInsAsync(ct).ConfigureAwait(false);
        return await DefaultAsync(store, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> ResetDefaultAsync(TemplateStore store, RouteApplier routes, CancellationToken ct)
    {
        await store.ResetDefaultAsync(ct).ConfigureAwait(false);
        await routes.FollowStandInsAsync(ct).ConfigureAwait(false);
        return await DefaultAsync(store, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> RefreshDefaultAsync(
        TemplateStore store, TemplateRefresher refresher, RouteApplier routes, CancellationToken ct)
    {
        var held = await store.DefaultAsync(ct).ConfigureAwait(false);
        if (held.Entries.Count > 0
            && await RefreshRangesAsync(held, store, refresher, routes, ct).ConfigureAwait(false) is { } refusal)
        {
            return refusal;
        }

        return await DefaultAsync(store, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> AddAsync(
        TemplateRequest request,
        HttpContext context,
        TemplateStore store,
        TemplateRefresher refresher,
        RouteApplier routes,
        CancellationToken ct)
    {
        var draft = TemplateAnswers.Draft(request);
        if (await ProxyRefusalAsync(draft.ProxyIds, [], context.RequestServices, ct).ConfigureAwait(false) is { } security)
        {
            return security;
        }
        if (await store.RefuseAsync(draft, 0, ct).ConfigureAwait(false) is { } refusal)
        {
            return Explain(refusal);
        }

        var full = await refresher.ResolveAsync(draft, ct).ConfigureAwait(false);
        var result = await store.AddAsync(full, TemplateAnswers.Members(request), ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        await routes.FollowStandInsAsync(ct).ConfigureAwait(false);
        var members = await store.MembersAsync(ct).ConfigureAwait(false);

        return Results.Created(
            $"/api/templates/{result.Record!.Id}",
            TemplateAnswers.Template(result.Record, Of(members, result.Record.Id)));
    }

    private static async Task<IResult> ChangeAsync(
        long id,
        TemplateRequest request,
        HttpContext context,
        TemplateStore store,
        TemplateRefresher refresher,
        RouteApplier routes,
        CancellationToken ct)
    {
        var held = await store.FindAsync(id, ct).ConfigureAwait(false);
        if (held is null)
        {
            return Missing(id);
        }

        var draft = TemplateAnswers.Change(request, held);
        if (await ProxyRefusalAsync(draft.ProxyIds, held.ProxyIds, context.RequestServices, ct).ConfigureAwait(false) is { } security)
        {
            return security;
        }
        if (await store.RefuseAsync(draft, id, ct).ConfigureAwait(false) is { } refusal)
        {
            return Explain(refusal);
        }

        var full = await refresher.ResolveAsync(draft, ct).ConfigureAwait(false);

        return await KeepAsync(id, full, TemplateAnswers.Members(request), store, routes, ct).ConfigureAwait(false);
    }

    internal static async Task<IResult?> ProxyRefusalAsync(IReadOnlyList<long>? selected, IReadOnlyList<long>? previous,
        IServiceProvider services, CancellationToken ct)
    {
        if (selected is not { Count: > 0 })
        {
            return null;
        }

        var store = services.GetRequiredService<TransportProxyStore>();
        var panel = services.GetRequiredService<PanelSettings>();
        var options = services.GetRequiredService<WebOptions>();
        foreach (var id in selected.Except(previous ?? []))
        {
            if (await store.FindAsync(id, ct).ConfigureAwait(false) is { } proxy
                && ProxySecurity.Check(proxy, Listening.Chain(options, panel), Listening.Key(options, panel),
                    selection: services.GetService<CertificateSelection>()) is { } fault)
            {
                return Refuse(StatusCodes.Status400BadRequest, fault.Code, fault.Message);
            }
        }

        return null;
    }

    private static async Task<IResult> FreeAsync(
        TemplateClientsRequest request,
        TemplateStore store,
        ConfigStore configs,
        RouteApplier routes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Clients is not { } clients)
        {
            return Refuse(StatusCodes.Status400BadRequest, "incomplete", "the clients without a template need the clients field");
        }

        if (await store.FreeAsync(clients, ct).ConfigureAwait(false) is { } refusal)
        {
            return Explain(refusal);
        }

        await routes.FollowStandInsAsync(ct).ConfigureAwait(false);

        return await DefaultsAsync(configs, store, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> RefreshAsync(
        long id,
        TemplateStore store,
        TemplateRefresher refresher,
        RouteApplier routes,
        CancellationToken ct)
    {
        var held = await store.FindAsync(id, ct).ConfigureAwait(false);
        if (held is null)
        {
            return Missing(id);
        }

        if (await RefreshRangesAsync(held, store, refresher, routes, ct).ConfigureAwait(false) is { } refusal)
        {
            return refusal;
        }

        return await FindAsync(id, store, ct).ConfigureAwait(false);
    }

    private static async Task<IResult?> RefreshRangesAsync(
        ClientTemplate held, TemplateStore store, TemplateRefresher refresher, RouteApplier routes, CancellationToken ct)
    {
        var pass = await refresher.RenewAsync(held, ct).ConfigureAwait(false);
        if (pass.Silence is { } silence)
        {
            return Refuse(StatusCodes.Status503ServiceUnavailable, "template-dns-unavailable", silence);
        }

        if (!await store.RenewAsync(pass.Template, ct).ConfigureAwait(false))
        {
            return Refuse(StatusCodes.Status409Conflict, "template-refresh-conflict", "the template changed during refresh");
        }

        await routes.FollowStandInsAsync(ct).ConfigureAwait(false);
        return null;
    }

    private static async Task<IResult> PreviewAsync(
        TemplatePreviewRequest request,
        TemplateRefresher refresher,
        CancellationToken ct)
    {
        var entries = TemplateAnswers.Entries(request.Entries);
        var dns = TemplateDnsRules.Keep(request.RoutingDns, entries);
        if ((TemplateList.Check(entries) ?? TemplateDnsRules.Check(dns)) is { } fault)
        {
            return Refuse(StatusCodes.Status400BadRequest, fault.Code, fault.Message);
        }

        var found = await refresher.FindAsync(entries, request.StandIns ?? TemplateDefaults.RouteByName, ct, dns).ConfigureAwait(false);

        return Results.Ok(TemplateAnswers.Preview(found, request.Entries));
    }

    private static async Task<IResult> RemoveAsync(long id, TemplateStore store, RouteApplier routes, CancellationToken ct)
    {
        var result = await store.RemoveAsync(id, ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        await routes.FollowStandInsAsync(ct).ConfigureAwait(false);

        return Results.NoContent();
    }

    private static async Task<IResult> KeepAsync(
        long id,
        ClientTemplate template,
        IReadOnlyList<long>? clients,
        TemplateStore store,
        RouteApplier routes,
        CancellationToken ct)
    {
        var result = await store.ChangeAsync(id, template, clients, ct).ConfigureAwait(false);
        if (!result.IsOk)
        {
            return Explain(result);
        }

        await routes.FollowStandInsAsync(ct).ConfigureAwait(false);
        var members = await store.MembersAsync(ct).ConfigureAwait(false);

        return Results.Ok(TemplateAnswers.Template(result.Record!, Of(members, id)));
    }

    private static IReadOnlyList<long> Of(IReadOnlyDictionary<long, IReadOnlyList<long>> members, long id) =>
        members.GetValueOrDefault(id) ?? [];

    private static IResult Missing(long id) =>
        Refuse(StatusCodes.Status404NotFound, "unknown-template", $"there is no template under the number {id}");

    private static IResult Explain(TemplateResult result) => Refuse(Status(result.Outcome), result.Code, result.Message);

    private static int Status(TemplateOutcome outcome) => outcome switch
    {
        TemplateOutcome.Unknown => StatusCodes.Status404NotFound,
        TemplateOutcome.NameTaken or TemplateOutcome.InUse => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status400BadRequest,
    };

    private static IResult Refuse(int status, string error, string message) =>
        Results.Json(new Failure(error, message), statusCode: status);
}
