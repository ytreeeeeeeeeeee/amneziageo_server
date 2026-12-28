using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Api.Firewall;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Subscriptions;

/// <summary>
/// The routes the settings of the subscriptions are managed through.
/// </summary>
public static class SubscriptionEndpoints
{
    /// <summary>
    /// Maps the routes of the settings of the subscriptions.
    /// </summary>
    public static IEndpointRouteBuilder MapSubscriptions(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/api/subscription").RequireScope(Scopes.ManageAccess).Recheck(ServiceChanges.Subscriptions);
        group.MapGet("/", ReadAsync);
        group.MapPut("/", (SubscriptionRequest request, [AsParameters] SaveContext context) =>
            SaveAsync(context, request, request.IsEnabled)).NotifyPeers("subscriptions");
        group.MapPut("/enabled/{enabled:bool}", (bool enabled, [AsParameters] SaveContext context) =>
            SaveAsync(context, null, enabled)).NotifyPeers("subscriptions");
        group.MapPost("/open", OpenAsync);

        return routes;
    }

    private static async Task<IResult> ReadAsync(
        SubscriptionStore store,
        SubscriptionState state,
        WebOptions options,
        CancellationToken ct)
    {
        var settings = await store.ReadAsync(ct).ConfigureAwait(false);

        return Results.Ok(SubscriptionAnswers.Settings(settings, state.Fault, options));
    }

    private sealed record SaveContext(
        HttpContext Http,
        SubscriptionStore Store,
        ConfigStore Configs,
        SubscriptionServer Server,
        SubscriptionState State,
        PanelSettings Panel,
        WebOptions Options,
        FirewallApplier Firewall,
        ILoggerFactory Loggers,
        CancellationToken Cancellation);

    private static async Task<IResult> SaveAsync(
        SaveContext input,
        SubscriptionRequest? request,
        bool enabled)
    {
        var held = await input.Store.ReadAsync(input.Cancellation).ConfigureAwait(false);
        var draft = request is null ? held with { IsEnabled = enabled } : SubscriptionAnswers.Draft(request, held);
        if (request is not null || enabled)
        {
            var logger = input.Loggers.CreateLogger(typeof(SubscriptionEndpoints));
            var fault = SubscriptionRules.Check(draft, input.Panel)
                ?? CertificateFiles.Check(draft.Certificate, draft.CertificateKey, logger);
            if (fault is not null)
            {
                return Refuse(fault.Code, fault.Message);
            }

            var port = draft.Separate ? draft.Port : default(int?);
            if (draft.IsEnabled && await input.Configs.SocketUnderAsync(port, draft.Path, input.Cancellation).ConfigureAwait(false) is { } socket)
            {
                var socketPath = ConfigServices.WebSocketPath(socket);
                var socketPort = ConfigServices.Port(socket);
                var message = $"the websocket of {socket.Name} comes under '/{socketPath}' on TCP port {socketPort}";
                return Refuse("subscription-path-taken", message);
            }

            var db = input.Http.RequestServices.GetRequiredService<AppDbContext>();
            var proxies = new TransportProxyStore(db);
            if (await proxies.UnderAsync(port, draft.Path, null, input.Cancellation).ConfigureAwait(false) is { } proxy)
            {
                var message = "the path is used by proxy " + proxy.Name;
                return Refuse("subscription-path-taken", message);
            }
        }

        var refused = await input.Server.ApplyAsync(draft, input.Cancellation).ConfigureAwait(false);
        if (refused.Length > 0)
        {
            return Refuse(refused, $"the host did not serve the subscriptions on port {draft.Port}");
        }

        var previous = request?.Keep == true ? await input.Firewall.PlanAsync(input.Cancellation).ConfigureAwait(false) : null;
        var saved = await input.Store.SaveAsync(draft, input.Cancellation).ConfigureAwait(false);
        await input.Http.RequestServices.GetRequiredService<AmneziaGeo.Server.Api.Services.ServiceServer>().SettleAsync(input.Cancellation).ConfigureAwait(false);
        await input.Firewall.SettleAsync(previous, input.Cancellation).ConfigureAwait(false);

        var answer = SubscriptionAnswers.Settings(saved, input.State.Fault, input.Options);
        return Results.Ok(answer);
    }

    // Holds the port of the subscriptions open in the firewall of the host at once, answering as a save does.
    private static async Task<IResult> OpenAsync(
        SubscriptionStore store,
        SubscriptionState state,
        WebOptions options,
        FirewallApplier firewall,
        CancellationToken ct)
    {
        var held = await store.ReadAsync(ct).ConfigureAwait(false);
        var saved = await store.SaveAsync(held with { Opened = true }, ct).ConfigureAwait(false);
        var sync = await firewall.SettleAsync(ct).ConfigureAwait(false);

        return sync.IsDone
            ? Results.Ok(SubscriptionAnswers.Settings(saved, state.Fault, options))
            : Results.Json(new Failure("firewall-refused", sync.Message), statusCode: StatusCodes.Status409Conflict);
    }

    private static IResult Refuse(string code, string message) =>
        Results.Json(new Failure(code, message), statusCode: StatusCodes.Status400BadRequest);
}
