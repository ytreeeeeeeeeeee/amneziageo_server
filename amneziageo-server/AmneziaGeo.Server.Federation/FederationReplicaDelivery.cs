using System.Buffers.Text;
using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Subscriptions;

namespace AmneziaGeo.Server.Api.Subscriptions;

internal sealed record FederationPublicAnswer(string View, string Role, FederationPublicProfile[] Profiles);

internal static class FederationReplicaDelivery
{
    internal static async Task WriteSubscriptionAsync(
        HttpContext context, string token, FederationStore store, FederationReplicaProtection protection,
        SubscriptionSettings settings, TimeProvider time, CancellationToken ct)
    {
        var document = await ReadAsync(context, token, store, protection, settings, time, "subscriptions", ct).ConfigureAwait(false);
        if (document?.Body is not { } body)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await SubscriptionAnswer.WriteNativeFeedAsync(context, body, settings with { Title = string.Empty })
            .ConfigureAwait(false);
    }

    internal static Task WatchSubscriptionAsync(
        HttpContext context,
        string token,
        IServiceScopeFactory scopes,
        LinkedProfileChanges changes,
        Func<SubscriptionSettings> current)
    {
        return changes.Subscriptions.WatchAsync(context, ReadRevisionAsync);

        async Task<string?> ReadRevisionAsync(CancellationToken ct)
        {
            using var scope = scopes.CreateScope();
            var services = scope.ServiceProvider;
            var store = services.GetRequiredService<FederationStore>();
            var protection = services.GetRequiredService<FederationReplicaProtection>();
            var time = services.GetRequiredService<TimeProvider>();
            var settings = current();
            var document = await ReadAsync(context, token, store, protection, settings, time, "subscriptions", ct, watch: true)
                .ConfigureAwait(false);
            var active = current();
            if (document?.Body is not { } body || !active.IsEnabled
                || !active.Domains.SequenceEqual(settings.Domains, StringComparer.OrdinalIgnoreCase))
            {
                return null;
            }

            return SubscriptionAnswer.Revision(body);
        }
    }

    internal static async Task WriteConfigAsync(
        HttpContext context, string token, long? memberId, FederationStore store, FederationReplicaProtection protection,
        SubscriptionSettings settings, TimeProvider time, CancellationToken ct, string? role = null)
    {
        var document = await ReadAsync(context, token, store, protection, settings, time, role, ct).ConfigureAwait(false);
        var links = document is null ? null : FederationReplicaFormat.Links(document.Body, document.MemberIds);
        var index = memberId is null && links?.Length == 1 ? 0
            : memberId is { } id && document?.MemberIds is { } ids ? Array.IndexOf(ids, id) : -1;
        if (links is null || index < 0)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await SubscriptionAnswer.WriteConfigLinkAsync(context, links[index], includeRevision: true).ConfigureAwait(false);
    }

    internal static async Task WritePublicAsync(HttpContext context, string token, FederationStore store,
        FederationReplicaProtection protection, SubscriptionSettings settings, TimeProvider time, string role, CancellationToken ct,
        long? memberId = null)
    {
        var document = await ReadAsync(context, token, store, protection, settings, time, role, ct, publicOnly: true)
            .ConfigureAwait(false);
        if (document?.PublicProfiles is not { } profiles || !FederationReplicaSync.ValidPublicDocument(document))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (memberId is { } id)
        {
            var profile = profiles.SingleOrDefault(item => item.MemberId == id);
            if (profile is null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            profiles = [profile];
        }

        var answer = new FederationPublicAnswer("public", role, [.. profiles.Select(item => item with { Proof = null })]);
        var json = JsonSerializer.Serialize(answer, FederationProtocol.Json);
        context.Response.Headers.ETag = "\"" + SubscriptionAnswer.Revision(json) + "\"";
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(json, ct).ConfigureAwait(false);
    }

    private static async Task<FederationReplicaDocument?> ReadAsync(
        HttpContext context,
        string token,
        FederationStore store,
        FederationReplicaProtection protection,
        SubscriptionSettings settings,
        TimeProvider time,
        string? role,
        CancellationToken ct,
        bool publicOnly = false,
        bool watch = false)
    {
        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        headers["Referrer-Policy"] = "no-referrer";
        headers.XContentTypeOptions = "nosniff";
        var method = watch ? HttpMethods.IsHead(context.Request.Method) : HttpMethods.IsGet(context.Request.Method);
        if (!method || !context.Request.IsHttps || !settings.IsEnabled
            || !FederationProtocol.ValidToken(token)
            || (settings.Domains.Count > 0 && !settings.Domains.Contains(context.Request.Host.Host, StringComparer.OrdinalIgnoreCase)))
        {
            return null;
        }

        var hash = RefreshTokenStore.Fingerprint(token);
        var cutoff = time.GetUtcNow() - FederationReplicaSync.CacheLifetime;
        var replica = await store.FindReplicaAsync(hash, cutoff, ct, role, publicOnly).ConfigureAwait(false);
        if (replica is null || replica.PublicOnly != publicOnly
            || !await context.RequestServices.GetRequiredService<IFederationAvailability>()
                .HasAsync(replica.Role, ct).ConfigureAwait(false))
        {
            return null;
        }

        return ReadCached(replica, protection, context.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(FederationReplicaDelivery).FullName!));
    }

    internal static FederationReplicaDocument? ReadCached(FederationReplica replica, FederationReplicaProtection protection, ILogger logger)
    {
        var encoded = Base64Url.EncodeToString(replica.TokenHash);
        if (protection.Read(encoded, replica.Body) is not { } body)
        {
            return null;
        }

        if (!replica.Extended)
        {
            return !replica.PublicOnly && replica.Role == "subscriptions" && FederationReplicaFormat.ValidBody(body) ? new FederationReplicaDocument(encoded, body) : null;
        }

        try
        {
            var document = JsonSerializer.Deserialize<FederationReplicaDocument>(body, FederationProtocol.Json);
            return document is not null && document.Extended && document.TokenHash == encoded
                && document.DeliveryRole == replica.Role && document.IsPublic == replica.PublicOnly ? document : null;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Invalid stored federation replica");
            return null;
        }
    }
}
