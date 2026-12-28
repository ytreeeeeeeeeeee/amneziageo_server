using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Core.Proxy;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Traffic;

namespace AmneziaGeo.Server.Api.Services;

internal sealed record LinkedNode(Guid Server, string Role, string Id, string Host, int Port, string Protocol,
    bool RequiresAuth, string SigningKey, long Expires, string Path = "");

internal sealed record LinkedNodes(int Version, Guid Issuer, string SigningKey, string Subscription, long Member,
    long Vpn, string ClientKey, string ServerKey, long Revision, LinkedNode[] Nodes);

internal sealed record LinkedAccess(Guid Server, string Role, string Address, string Baseline, FederationSignedMessage Pass);
internal sealed record LinkedAccessList(long Revision, LinkedAccess[] Entries);

internal sealed record LinkedOffers(LinkedNodes Catalog, LinkedAccessList Access, LinkedVpnList Vpn);

internal sealed class LinkedNodesOffer(IServiceScopeFactory scopes, TimeProvider time, ILogger<LinkedNodesOffer> logger) : IHelloFeature
{
    internal const string Feature = "linkedNodes";
    public string Name => Feature;

    internal static string Target(string host, int port) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{host}:{port}"))));

    public async ValueTask<object?> OfferAsync(HelloPeer peer, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var provider = scope.ServiceProvider;
            var store = provider.GetRequiredService<FederationStore>();
            var now = time.GetUtcNow();
            var identity = await store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
            var nodes = new List<LinkedNode>();
            var access = new List<LinkedAccess>();
            var vpn = new List<LinkedVpnEntry>();
            var client = peer.Client;
            var baseline = default(string);
            var subscription = LinkedProfileAccess.Subscription(identity.ServerId, client.SubscriptionId);
            if (client.IsEnabled && peer.Endpoint.IsEnabled && client.ConfigId == peer.Endpoint.Id
                && !provider.GetRequiredService<TrafficLedger>().IsSpent(client))
            {
                var sync = provider.GetRequiredService<FederationSync>();
                var available = provider.GetRequiredService<IFederationAvailability>();
                foreach (var state in await store.ListExchangeAsync(ct).ConfigureAwait(false))
                {
                    if (state.Credentials is not { } link || state.Error == "unauthorized"
                        || state.LastSuccessAt is not { } success || success + FederationSync.CacheLifetime <= now
                        || FederationProtocol.Address(state.Peer.HttpsAddress) is not { } origin)
                    {
                        continue;
                    }

                    var expires = (success + FederationSync.CacheLifetime).UtcTicks;
                    var server = state.Peer.Id;
                    var key = Base64Url.EncodeToString(link.PeerKey);
                    foreach (var catalog in sync.Answer(state).Exchange.Catalogs)
                    {
                        var published = Published(state, catalog, origin, peer, expires).ToArray();
                        if (catalog.Role == "amnezia" && published.Length > 0)
                        {
                            var prepared = await LinkedVpn.ReadAsync(provider, state, published, client.PublicKey, now, logger, ct)
                                .ConfigureAwait(false);
                            if (prepared is not null)
                            {
                                vpn.Add(prepared);
                            }
                        }

                        nodes.AddRange(published);
                    }

                    foreach (var policy in state.Policy.Roles.Where(item => item.PublishToClients && item.SendCatalog
                        && item.Role is "subscriptions" or "amnezia"))
                    {
                        var role = policy.Role;
                        if (!FederationReplicaSync.CanSendPublic(state, role)
                            || !FederationReplicaFeeds.EligiblePublic(client, peer.Endpoint, role)
                            || !await available.HasAsync(role, ct).ConfigureAwait(false)
                            || await GrantAsync(store, server, link.LinkId, role, peer, ct).ConfigureAwait(false) is not { } grant)
                        {
                            continue;
                        }

                        if (baseline is null)
                        {
                            var current = await provider.GetRequiredService<SubscriptionFeed>().PublicReplicaAsync(peer.Endpoint, client, ct)
                                .ConfigureAwait(false);
                            if (current is null)
                            {
                                continue;
                            }

                            baseline = LinkedProfileAccess.Digest(current);
                        }

                        var address = new Uri(origin, LinkedProfileAccess.Path).AbsoluteUri;
                        var pass = new ProfilePass(LinkedProfileAccess.Purpose, identity.ServerId, server, link.LinkId,
                            role, Base64Url.EncodeToString(grant), subscription, client.Id, peer.Endpoint.Id,
                            client.PublicKey, peer.Endpoint.PublicKey, expires, address);
                        nodes.Add(new LinkedNode(server, role, "profile", origin.IdnHost, origin.Port, "https", true, key, expires));
                        access.Add(new LinkedAccess(server, role, address, baseline,
                            FederationSignatures.SignDocument(identity, pass)));
                    }
                }
            }

            var catalogNodes = nodes.DistinctBy(item => (item.Server, item.Role, item.Id)).Take(128).ToArray();
            var permissions = access.Where(entry => catalogNodes.Any(item =>
                item.Id == "profile" && entry.Server == item.Server && entry.Role == item.Role)).ToArray();
            return new LinkedOffers(new LinkedNodes(1, identity.ServerId, FederationSignatures.PublicKey(identity), subscription,
                client.Id, peer.Endpoint.Id, client.PublicKey, peer.Endpoint.PublicKey, now.UtcTicks, catalogNodes),
                new LinkedAccessList(now.UtcTicks, permissions), LinkedVpn.List(now.UtcTicks, catalogNodes, vpn));
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not read the linked nodes for client {ClientId}", peer.Client.Id);
            return null;
        }
    }

    internal static IEnumerable<LinkedNode> Published(FederationExchangeState state, FederationCatalog catalog,
        Uri origin, HelloPeer peer, long expires)
    {
        if (state.Credentials is not { } link || !catalog.PublishToClients || !catalog.Available
            || !state.Policy.Roles.Any(role => role.Role == catalog.Role && role.ReceiveCatalog)
            || FederationReplicaSync.Direction(state, catalog.Role) is not ("both" or "receive"))
        {
            yield break;
        }

        var key = Base64Url.EncodeToString(link.PeerKey);
        if (catalog.Role is "updates" or "subscriptions")
        {
            var port = catalog.Role == "subscriptions" ? catalog.Items.FirstOrDefault()?.Port : catalog.ServicePort;
            yield return new LinkedNode(state.Peer.Id, catalog.Role, "service", origin.IdnHost, port ?? origin.Port,
                "https", catalog.Role == "subscriptions", key, expires, catalog.ServicePath ?? "");
            yield break;
        }

        foreach (var item in catalog.Items)
        {
            if (catalog.Role == "proxy" && (item.TargetHashes is not { } targets
                || !ProxyTargetRules.TryHost(peer.Endpoint.Host, out var host)
                || !targets.Contains("*", StringComparer.Ordinal) && !targets.Contains(Target(host, peer.Endpoint.ListenPort), StringComparer.Ordinal)))
            {
                continue;
            }

            if (item.Address is { } address && item.Port is { } endpointPort)
            {
                yield return new LinkedNode(state.Peer.Id, catalog.Role, item.Id, address, endpointPort,
                    item.Transport ?? "amneziawg", item.RequiresAuth ?? true, key, expires);
            }
        }
    }

    internal static async Task<byte[]?> GrantAsync(FederationStore store, Guid server, string link, string role,
        HelloPeer peer, CancellationToken ct)
    {
        var hash = RefreshTokenStore.Fingerprint(peer.Client.SubscriptionId);
        var singles = await store.GetReplicaGrantsAsync(server, link, ct, role, publicOnly: true).ConfigureAwait(false);
        var selected = singles.FirstOrDefault(item => item.ClientId == peer.Client.Id
            && CryptographicOperations.FixedTimeEquals(item.SourceTokenHash, hash));
        if (selected is not null || role != "subscriptions")
        {
            return selected?.TokenHash;
        }

        var groups = await store.GetReplicaGroupGrantsAsync(server, link, ct, publicOnly: true).ConfigureAwait(false);
        return groups.FirstOrDefault(item => CryptographicOperations.FixedTimeEquals(item.SourceTokenHash, hash))?.TokenHash;
    }
}
