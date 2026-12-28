using System.Security.Cryptography;
using System.Text;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Host;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record FederationReplicaGrantRequest(
    long[]? ClientIds, long[]? ExpectedClientIds, string? ExpectedLinkVersion,
    FederationReplicaGroupSelection[]? Groups = null, Guid[]? ExpectedGroupIds = null);

internal sealed record FederationReplicaChoice(long ClientId, string Name, string InterfaceName, bool Available);

internal sealed record FederationReplicaGroupChoice(
    long AnchorClientId, Guid? GrantId, string Version, bool Available, FederationReplicaChoice[] Members);

internal sealed record FederationReplicaGrantAnswer(
    long[] ClientIds, FederationReplicaChoice[] Choices, int Limit, string LinkVersion, FederationReplicaGroupChoice[] Groups);

internal sealed record FederationReplicaLink(long ClientId, string Url, Guid? GroupId = null);

internal sealed record FederationReplicaGrantSaved(
    long[] ClientIds, FederationReplicaLink[] Links, FederationReplicaGroupChoice[] Groups);

internal static class FederationReplicaAdmin
{
    internal static void MapFederationReplicaAdmin(this IEndpointRouteBuilder routes)
    {
        var admin = routes.MapGroup("/api/federation/peers/{serverId:guid}/replication")
            .RequireScope(Scopes.ManageAccess)
            .RequireScope(Scopes.ManageRouting)
            .RequireScope(Scopes.ManageClients);
        admin.MapGet("", ReadAsync);
        admin.MapPut("", SaveAsync).WithMetadata(new RequestSizeLimitAttribute(FederationProtocol.MaxBodyBytes));
    }

    internal static async Task<IResult> ReadAsync(
        Guid serverId, string? role, string? view, HttpContext http, FederationStore store,
        IFederationAvailability available, AppDbContext db, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var kind = role ?? "subscriptions";
        var publicOnly = view == "public";
        if (!ReplicaRole(kind) || !ReplicaView(view)
            || await store.FindExchangeAsync(serverId, ct).ConfigureAwait(false) is not { Credentials: { } link } state
            || !CanSend(state, kind, publicOnly) || !await available.HasAsync(kind, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        var grants = await store.GetReplicaGrantsAsync(serverId, link.LinkId, ct, kind, publicOnly).ConfigureAwait(false);
        var ids = grants.Select(one => one.ClientId).Order().ToArray();
        var choices = await ReadChoicesAsync(db, ids, kind, publicOnly, ct).ConfigureAwait(false);
        var groups = kind == "subscriptions"
            ? await ReadGroupsAsync(store, serverId, link.LinkId, choices, publicOnly, ct).ConfigureAwait(false)
            : [];
        var otherViewGrants = await store.GetReplicaGrantsAsync(serverId, link.LinkId, ct, kind, !publicOnly).ConfigureAwait(false);
        var otherViewGroups = kind == "subscriptions"
            ? await store.GetReplicaGroupGrantsAsync(serverId, link.LinkId, ct, !publicOnly).ConfigureAwait(false)
            : [];
        var limit = Math.Max(0, FederationStore.MaxReplicaGrants - otherViewGrants.Length - otherViewGroups.Length);
        return Results.Ok(new FederationReplicaGrantAnswer(
            ids, [.. choices.Select(row => row.Choice).Where(one => one.Available || ids.Contains(one.ClientId))],
            limit, LinkVersion(link.LinkId, state.Policy.Revision, kind, publicOnly), groups));
    }

    private static async Task<ReplicaChoiceRow[]> ReadChoicesAsync(
        AppDbContext db, long[] selected, string role, bool publicOnly, CancellationToken ct)
    {
        var rows = await (
            from member in db.Clients.AsNoTracking()
            join endpoint in db.Configs.AsNoTracking() on member.ConfigId equals endpoint.Id
            where role == "amnezia" || member.SubscriptionId != "" || selected.Contains(member.Id)
            let active = member.IsEnabled && endpoint.IsEnabled && (publicOnly || member.PrivateKey != "")
                && endpoint.ListenPort > 0 && endpoint.ListenPort <= 65535
            orderby member.Name, endpoint.Name, member.Id
            select new
            {
                member.Id, member.Name, InterfaceName = endpoint.Name, endpoint.Host, ServerKey = endpoint.PublicKey,
                ClientKey = publicOnly ? member.PublicKey : null, member.SubscriptionId, Active = active,
            })
            .ToListAsync(ct).ConfigureAwait(false);
        return [.. rows.Select(one => new ReplicaChoiceRow(one.SubscriptionId, new FederationReplicaChoice(
            one.Id, one.Name, one.InterfaceName, one.Active && (role == "amnezia" || ClientRules.IsSubscription(one.SubscriptionId))
                && FederationReplicaFeeds.EligibleHost(one.Host) && Curve25519.IsKey(one.ServerKey)
                && (!publicOnly || Curve25519.IsKey(one.ClientKey)))))];
    }

    private static async Task<FederationReplicaGroupChoice[]> ReadGroupsAsync(
        FederationStore store, Guid serverId, string linkId, ReplicaChoiceRow[] choices, bool publicOnly, CancellationToken ct)
    {
        var grants = await store.GetReplicaGroupGrantsAsync(serverId, linkId, ct, publicOnly).ConfigureAwait(false);
        var bySource = grants.ToDictionary(one => Convert.ToHexString(one.SourceTokenHash), StringComparer.Ordinal);
        return [.. choices.Where(one => ClientRules.IsSubscription(one.SubscriptionId))
            .GroupBy(one => one.SubscriptionId, StringComparer.Ordinal)
            .Select(group =>
            {
                var members = group.Select(one => one.Choice).ToArray();
                var grant = bySource.GetValueOrDefault(Convert.ToHexString(RefreshTokenStore.Fingerprint(group.Key)));
                var anchor = grant?.AnchorClientId ?? members.Min(one => one.ClientId);
                var version = FederationStore.ReplicaGroupVersion(group.Key, members.Select(one => one.ClientId));
                return new FederationReplicaGroupChoice(anchor, grant?.Id, version,
                    members.Length <= FederationStore.MaxReplicaMembers && members.Any(one => one.Available), members);
            })
            .Where(group => group.GrantId is not null || group.Members.Length > 1)];
    }

    internal static async Task<IResult> SaveAsync(
        Guid serverId, string? role, string? view, FederationReplicaGrantRequest request, HttpContext http, FederationStore store,
        ClientStore clients, ConfigStore configs, AppDbContext db, IFederationAvailability available,
        FederationOperations operations, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.IsHttps)
        {
            return Refuse(403, "federation-replica-https", "manage replication using HTTPS");
        }

        var kind = role ?? "subscriptions";
        var publicOnly = view == "public";
        var groups = request.Groups ?? [];
        var expectedGroups = request.ExpectedGroupIds ?? [];
        if (!ReplicaRole(kind) || !ReplicaView(view) || request.ClientIds is not { } wanted || request.ExpectedClientIds is not { } expected
            || !Valid(wanted) || !Valid(expected) || !Valid(groups, expectedGroups, kind)
            || wanted.Length + groups.Length > FederationStore.MaxReplicaGrants
            || expected.Length + expectedGroups.Length > FederationStore.MaxReplicaGrants)
        {
            return Refuse(400, "federation-replica-selection", "select eligible configurations within the allowed limit");
        }

        using var hold = operations.TryHold(serverId);
        if (hold is null)
        {
            return Refuse(409, "federation-busy", "another operation for this server is in progress");
        }

        if (await store.FindExchangeAsync(serverId, ct).ConfigureAwait(false) is not { Credentials: { } link } state
            || !CanSend(state, kind, publicOnly) || !await available.HasAsync(kind, ct).ConfigureAwait(false)
            || FederationProtocol.Address(state.Peer.HttpsAddress) is not { } panel)
        {
            return Results.NotFound();
        }

        if (!string.Equals(request.ExpectedLinkVersion, LinkVersion(link.LinkId, state.Policy.Revision, kind, publicOnly), StringComparison.Ordinal))
        {
            return Changed();
        }

        var grants = await store.GetReplicaGrantsAsync(serverId, link.LinkId, ct, kind, publicOnly).ConfigureAwait(false);
        var existing = grants.Select(one => one.ClientId).Order().ToArray();
        if (!existing.SequenceEqual(expected.Order()))
        {
            return Changed();
        }

        foreach (var id in wanted.Except(existing))
        {
            if (await clients.FindAsync(id, ct).ConfigureAwait(false) is not { } member
                || await configs.FindAsync(member.ConfigId, ct).ConfigureAwait(false) is not { } endpoint
                || !(publicOnly ? FederationReplicaFeeds.EligiblePublic(member, endpoint, kind)
                    : FederationReplicaFeeds.Eligible(member, endpoint, kind)))
            {
                return Refuse(400, "federation-replica-selection", "select eligible configurations within the allowed limit");
            }
        }

        if (groups.Any(one => one.GrantId is null))
        {
            var rows = await ReadChoicesAsync(db, [], kind, publicOnly, ct).ConfigureAwait(false);
            var choices = await ReadGroupsAsync(store, serverId, link.LinkId, rows, publicOnly, ct).ConfigureAwait(false);
            if (groups.Any(one => one.GrantId is null && !choices.Any(choice => choice is { GrantId: null, Available: true }
                && choice.AnchorClientId == one.AnchorClientId && choice.Version == one.Version)))
            {
                return Changed();
            }
        }

        var created = await store.SetReplicaSelectionsAsync(serverId, link.LinkId, wanted, expected, groups, expectedGroups, ct, kind, publicOnly)
            .ConfigureAwait(false);
        if (created is null)
        {
            return Changed();
        }

        if (created.Clients.Length > 0 || created.Groups.Length > 0
            || wanted.Length != expected.Length || groups.Length != expectedGroups.Length)
        {
            http.RequestServices.GetService<FederationChanges>()?.Selected(serverId, link.LinkId, kind);
        }

        var prefix = publicOnly ? "api/federation/public" : "api/federation";
        var resource = kind == "amnezia" ? "configs" : kind;
        var links = created.Clients.Select(one => new FederationReplicaLink(
            one.ClientId, new Uri(panel, $"{prefix}/{resource}/{one.Token}").AbsoluteUri))
            .Concat(created.Groups.Select(one => new FederationReplicaLink(
                one.AnchorClientId, new Uri(panel, $"{prefix}/subscriptions/{one.Token}").AbsoluteUri, one.Id)))
            .ToArray();
        var savedGroups = kind == "subscriptions"
            ? await ReadGroupsAsync(store, serverId, link.LinkId,
                await ReadChoicesAsync(db, [], kind, publicOnly, ct).ConfigureAwait(false), publicOnly, ct).ConfigureAwait(false)
            : [];
        return Results.Ok(new FederationReplicaGrantSaved(wanted.Order().ToArray(), links, savedGroups));
    }

    private sealed record ReplicaChoiceRow(string SubscriptionId, FederationReplicaChoice Choice);

    private static string LinkVersion(string linkId, long policyRevision, string role, bool publicOnly) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(publicOnly
            ? FormattableString.Invariant($"ageo-public-replica-grant:{linkId}:{policyRevision}:{role}")
            : FormattableString.Invariant($"ageo-replica-grant:{linkId}:{policyRevision}"))));

    private static bool ReplicaRole(string role) => role is "subscriptions" or "amnezia";

    private static bool ReplicaView(string? view) => view is null or "full" or "public";

    private static bool CanSend(FederationExchangeState state, string role, bool publicOnly) =>
        publicOnly ? FederationReplicaSync.CanSendPublic(state, role) : FederationReplicaSync.CanSendOriginals(state, role);

    private static bool Valid(long[] ids) =>
        ids.Length <= FederationStore.MaxReplicaGrants && ids.All(id => id > 0) && ids.Distinct().Count() == ids.Length;

    private static bool Valid(FederationReplicaGroupSelection[] groups, Guid[] expected, string role) =>
        (role == "subscriptions" || groups.Length + expected.Length == 0)
        && groups.Length <= FederationStore.MaxReplicaGrants && expected.Length <= FederationStore.MaxReplicaGrants
        && groups.All(one => one is { AnchorClientId: > 0 } && (one.GrantId is { } id
            ? id != Guid.Empty && expected.Contains(id)
            : one.Version is { Length: 64 } && one.Version.All(Uri.IsHexDigit)))
        && groups.Where(one => one.GrantId is not null).Select(one => one.GrantId).Distinct().Count()
            == groups.Count(one => one.GrantId is not null)
        && groups.Where(one => one.GrantId is null).Select(one => one.AnchorClientId).Distinct().Count()
            == groups.Count(one => one.GrantId is null)
        && expected.All(one => one != Guid.Empty) && expected.Distinct().Count() == expected.Length;

    private static IResult Changed() =>
        Refuse(409, "federation-replica-changed", "reload the grants and try again");

    private static IResult Refuse(int status, string error, string message) =>
        Results.Json(new Failure(error, message), statusCode: status);
}
