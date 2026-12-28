using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Subscriptions;

internal static class FederationReplicaFeedEndpoints
{
    internal static IEndpointRouteBuilder MapFederationReplicaFeeds(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/federation");
        group.MapGet("/subscriptions/{token}", WriteSubscriptionAsync);
        group.MapMethods("/subscriptions/{token}", [HttpMethods.Head], WatchSubscriptionAsync);
        group.MapGet("/configs/{token}", WriteOneConfigAsync);
        group.MapGet("/configs/{token}/{memberId:long}", WriteMemberConfigAsync);
        group.MapGet("/public/subscriptions/{token}", WritePublicSubscriptionAsync);
        group.MapGet("/public/subscriptions/{token}/{memberId:long}", WritePublicSubscriptionMemberAsync);
        group.MapGet("/public/configs/{token}", WritePublicConfigAsync);
        group.MapGet("/public/configs/{token}/{memberId:long}", WritePublicMemberAsync);

        return routes;
    }

    private static Task WatchSubscriptionAsync(
        HttpContext context,
        string token,
        IServiceScopeFactory scopes,
        LinkedProfileChanges changes,
        SubscriptionState state) =>
        FederationReplicaDelivery.WatchSubscriptionAsync(context, token, scopes, changes,
            () => state.Current with { Domains = [] });

    private static Task WriteSubscriptionAsync(HttpContext context, string token, FederationStore store,
        FederationReplicaProtection protection, SubscriptionState state, TimeProvider time, CancellationToken ct) =>
        FederationReplicaDelivery.WriteSubscriptionAsync(context, token, store, protection,
            state.Current with { Domains = [] }, time, ct);

    private static Task WritePublicSubscriptionAsync(HttpContext context, string token, FederationStore store,
        FederationReplicaProtection protection, SubscriptionState state, TimeProvider time, CancellationToken ct) =>
        FederationReplicaDelivery.WritePublicAsync(context, token, store, protection,
            state.Current with { Domains = [] }, time, "subscriptions", ct);

    private static Task WritePublicSubscriptionMemberAsync(HttpContext context, string token, long memberId, FederationStore store,
        FederationReplicaProtection protection, SubscriptionState state, TimeProvider time, CancellationToken ct) =>
        FederationReplicaDelivery.WritePublicAsync(context, token, store, protection,
            state.Current with { Domains = [] }, time, "subscriptions", ct, memberId);

    private static Task WritePublicConfigAsync(HttpContext context, string token, FederationStore store,
        FederationReplicaProtection protection, SubscriptionState state, TimeProvider time, CancellationToken ct) =>
        FederationReplicaDelivery.WritePublicAsync(context, token, store, protection,
            state.Current with { Domains = [], IsEnabled = true }, time, "amnezia", ct);

    private static Task WritePublicMemberAsync(HttpContext context, string token, long memberId, FederationStore store,
        FederationReplicaProtection protection, SubscriptionState state, TimeProvider time, CancellationToken ct) =>
        FederationReplicaDelivery.WritePublicAsync(context, token, store, protection,
            state.Current with { Domains = [], IsEnabled = true }, time, "amnezia", ct, memberId);

    private static Task WriteOneConfigAsync(HttpContext context, string token, FederationStore store,
        FederationReplicaProtection protection, SubscriptionState state, TimeProvider time, CancellationToken ct) =>
        WriteConfigAsync(context, token, null, store, protection, state, time, ct);

    private static Task WriteMemberConfigAsync(HttpContext context, string token, long memberId, FederationStore store,
        FederationReplicaProtection protection, SubscriptionState state, TimeProvider time, CancellationToken ct) =>
        WriteConfigAsync(context, token, memberId, store, protection, state, time, ct);

    private static Task WriteConfigAsync(HttpContext context, string token, long? memberId, FederationStore store,
        FederationReplicaProtection protection, SubscriptionState state, TimeProvider time, CancellationToken ct)
    {
        var settings = state.Current;
        return FederationReplicaDelivery.WriteConfigAsync(context, token, memberId, store, protection,
            settings with { Domains = [], IsEnabled = true }, time, ct, settings.IsEnabled ? null : "amnezia");
    }
}
