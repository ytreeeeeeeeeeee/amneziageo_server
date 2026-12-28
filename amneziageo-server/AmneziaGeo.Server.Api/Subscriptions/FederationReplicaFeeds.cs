using System.Buffers.Text;
using System.Security.Cryptography;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Traffic;

namespace AmneziaGeo.Server.Api.Subscriptions;

internal sealed class FederationReplicaFeeds(
    FederationStore store,
    ClientStore clients,
    ConfigStore configs,
    SubscriptionState subscriptions,
    SubscriptionFeed feed,
    TrafficLedger ledger, TimeProvider? clock = null) : IFederationReplicaSource
{
    public async Task<FederationReplicaDocument[]> BuildAsync(FederationExchangeState state, int version, CancellationToken ct)
    {
        if (state.Credentials is not { } link)
        {
            return [];
        }

        var replicas = new List<FederationReplicaDocument>();
        foreach (var role in new[] { "subscriptions", "amnezia" })
        {
            if (role == "subscriptions" ? !subscriptions.Current.IsEnabled : version < FederationReplicaSync.ExpandedVersion)
            {
                continue;
            }

            if (FederationReplicaSync.SupportsPublic(version) && FederationReplicaSync.CanSendOriginals(state, role))
            {
                await AddRoleAsync(replicas, state.Peer.Id, link.LinkId, role, version, ct, publicOnly: false, null).ConfigureAwait(false);
            }

            if (FederationReplicaSync.SupportsPublic(version) && FederationReplicaSync.CanSendPublic(state, role))
            {
                var signing = state.Policy.Roles.Any(item => item.Role == role && item.PublishToClients)
                    ? await store.GetSigningIdentityAsync(ct).ConfigureAwait(false) : null;
                await AddRoleAsync(replicas, state.Peer.Id, link.LinkId, role, version, ct, publicOnly: true, signing).ConfigureAwait(false);
            }
        }

        return [.. replicas];
    }

    private async Task AddRoleAsync(List<FederationReplicaDocument> replicas, Guid peerId, string linkId, string role,
        int version, CancellationToken ct, bool publicOnly, FederationSigningIdentity? signing)
    {
        var bind = signing is not null && role == "subscriptions" && version == FederationReplicaSync.BoundVersion;
        await AddClientsAsync(replicas, peerId, linkId, role, ct, publicOnly, signing, bind).ConfigureAwait(false);
        if (role == "subscriptions" && version >= FederationReplicaSync.ExpandedVersion)
        {
            await AddGroupsAsync(replicas, peerId, linkId, ct, publicOnly, signing, bind).ConfigureAwait(false);
        }
    }

    private async Task AddClientsAsync(
        List<FederationReplicaDocument> replicas,
        Guid peerId,
        string linkId,
        string role,
        CancellationToken ct,
        bool publicOnly,
        FederationSigningIdentity? signing,
        bool bind)
    {
        var grants = await store.GetReplicaGrantsAsync(peerId, linkId, ct, role, publicOnly).ConfigureAwait(false);
        var outgoing = new List<FederationReplicaDocument>(grants.Length);
        var clientIds = grants.Select(grant => grant.ClientId);
        var members = await clients.ByIdsAsync(clientIds, ct).ConfigureAwait(false);
        var configIds = members.Values.Select(member => member.ConfigId);
        var endpoints = await configs.ByIdsAsync(configIds, ct).ConfigureAwait(false);
        var builtFor = new Dictionary<string, long>(StringComparer.Ordinal);
        var shared = default(SubscriptionFeed.ProfileSettings);
        foreach (var grant in grants)
        {
            if (!members.TryGetValue(grant.ClientId, out var member)
                || !Matches(member, grant.SourceTokenHash) || ledger.IsSpent(member)
                || !endpoints.TryGetValue(member.ConfigId, out var endpoint)
                || !CanExport(member, endpoint, role, publicOnly))
            {
                continue;
            }

            shared ??= await feed.ReadProfileSettingsAsync(ct).ConfigureAwait(false);
            var hash = Base64Url.EncodeToString(grant.TokenHash);
            builtFor[hash] = member.Id;
            if (publicOnly)
            {
                if (SubscriptionFeed.PublicReplica(endpoint, member, shared) is { } profile)
                {
                    var bindings = bind ? new List<FederationSignedMessage>(1) : null;
                    var signed = WithProof(profile, signing, endpoint, member, role, bindings);
                    var document = PublicDocument(hash, role, [signed], bindings);
                    outgoing.Add(document);
                }

                continue;
            }

            var body = (await feed.ReplicaAsync(endpoint, member, shared, ct).ConfigureAwait(false)).Body;
            if (body.Length > FederationReplicaSync.MaxDocumentBytes)
            {
                throw new InvalidDataException("A federated configuration exceeds the export limit.");
            }

            outgoing.Add(new FederationReplicaDocument(hash, body,
                [member.Id], role == "amnezia" ? role : null));
        }

        if (outgoing.Count == 0)
        {
            return;
        }

        var confirmed = await clients.ByIdsAsync(clientIds, ct).ConfigureAwait(false);
        var confirmedEndpoints = await configs.ByIdsAsync(configIds, ct).ConfigureAwait(false);
        var current = await store.GetReplicaGrantsAsync(peerId, linkId, ct, role, publicOnly).ConfigureAwait(false);
        var allowed = current.Select(grant => (Grant: grant, Hash: Base64Url.EncodeToString(grant.TokenHash)))
            .Where(item => builtFor.TryGetValue(item.Hash, out var clientId) && clientId == item.Grant.ClientId)
            .Select(item => item.Grant)
            .Where(grant =>
            members.TryGetValue(grant.ClientId, out var member)
            && confirmed.TryGetValue(grant.ClientId, out var latest)
            && (latest.UpdatedUtc, latest.ConfigId) == (member.UpdatedUtc, member.ConfigId)
            && endpoints.TryGetValue(member.ConfigId, out var endpoint)
            && confirmedEndpoints.TryGetValue(member.ConfigId, out var latestEndpoint)
            && latestEndpoint.UpdatedUtc == endpoint.UpdatedUtc
            && Matches(latest, grant.SourceTokenHash) && CanExport(latest, latestEndpoint, role, publicOnly)
            && !ledger.IsSpent(latest))
            .Select(grant => grant.TokenHash);
        AddCurrent(replicas, outgoing, allowed);
    }

    private async Task AddGroupsAsync(
        List<FederationReplicaDocument> replicas,
        Guid peerId,
        string linkId,
        CancellationToken ct,
        bool publicOnly,
        FederationSigningIdentity? signing,
        bool bind)
    {
        var grants = await store.GetReplicaGroupGrantsAsync(peerId, linkId, ct, publicOnly).ConfigureAwait(false);
        var outgoing = new List<FederationReplicaDocument>(grants.Length);
        var endpoints = await configs.ListAsync(ct).ConfigureAwait(false);
        var anchorIds = grants.Select(grant => grant.AnchorClientId);
        var anchors = await clients.ByIdsAsync(anchorIds, ct).ConfigureAwait(false);
        var shared = default(SubscriptionFeed.ProfileSettings);
        foreach (var grant in grants)
        {
            if (!anchors.TryGetValue(grant.AnchorClientId, out var anchor) || !Matches(anchor, grant.SourceTokenHash))
            {
                var active = await store.GetReplicaGroupGrantsAsync(peerId, linkId, ct, publicOnly).ConfigureAwait(false);
                if (active.Any(item => item.Id == grant.Id))
                {
                    throw new InvalidDataException("A federated subscription changed during export.");
                }

                continue;
            }

            var members = await clients.SubscribedAsync(anchor.SubscriptionId, ct).ConfigureAwait(false);
            if (members.Count > FederationStore.MaxReplicaMembers)
            {
                throw new InvalidDataException("A federated subscription has too many configurations.");
            }

            var ids = new List<long>(members.Count);
            var links = new List<string>(members.Count);
            var profiles = new List<FederationPublicProfile>(members.Count);
            var bindings = bind ? new List<FederationSignedMessage>(members.Count) : null;
            var bytes = 0;
            var copies =
                from endpoint in endpoints
                join member in members on endpoint.Id equals member.ConfigId
                where CanExport(member, endpoint, "subscriptions", publicOnly) && !ledger.IsSpent(member)
                select (endpoint, member);
            foreach (var (endpoint, member) in copies)
            {
                shared ??= await feed.ReadProfileSettingsAsync(ct).ConfigureAwait(false);
                if (publicOnly)
                {
                    if (SubscriptionFeed.PublicReplica(endpoint, member, shared) is { } view)
                    {
                        var signed = WithProof(view, signing, endpoint, member, "subscriptions", bindings);
                        profiles.Add(signed);
                    }

                    continue;
                }

                var config = await feed.ReplicaAsync(endpoint, member, shared, ct).ConfigureAwait(false);
                var profile = config.Links.Single();
                bytes += profile.Length + (links.Count > 0 ? 1 : 0);
                if (bytes > FederationReplicaSync.MaxDocumentBytes / 4 * 3)
                {
                    throw new InvalidDataException("A federated subscription exceeds the export limit.");
                }

                ids.Add(member.Id);
                links.Add(profile);
            }

            if (links.Count > 0 || profiles.Count > 0)
            {
                var confirm = await clients.SubscribedAsync(anchor.SubscriptionId, ct).ConfigureAwait(false);
                if (!members.Select(item => (item.Id, item.UpdatedUtc)).SequenceEqual(confirm.Select(item => (item.Id, item.UpdatedUtc))))
                {
                    throw new InvalidDataException("A federated subscription changed during export.");
                }

                var hash = Base64Url.EncodeToString(grant.TokenHash);
                if (publicOnly)
                {
                    var document = PublicDocument(hash, "subscriptions", [.. profiles], bindings);
                    outgoing.Add(document);
                }
                else
                {
                    var full = new ClientFeed(links, 0, 0, 0);
                    var document = new FederationReplicaDocument(hash, full.Body, [.. ids]);
                    outgoing.Add(document);
                }
            }
        }

        var current = await store.GetReplicaGroupGrantsAsync(peerId, linkId, ct, publicOnly).ConfigureAwait(false);
        AddCurrent(replicas, outgoing, current.Select(item => item.TokenHash));
    }

    private FederationPublicProfile WithProof(
        FederationPublicProfile profile,
        FederationSigningIdentity? signing,
        ServerConfig endpoint,
        TunnelClient member,
        string role,
        List<FederationSignedMessage>? bindings)
    {
        var revision = (clock ?? TimeProvider.System).GetUtcNow().UtcTicks;
        return signing is null ? profile : LinkedProfileAccess.Sign(signing, role, endpoint, member, profile, revision, bindings);
    }

    private static FederationReplicaDocument PublicDocument(
        string hash,
        string role,
        FederationPublicProfile[] profiles,
        List<FederationSignedMessage>? bindings)
    {
        var explicitRole = role == "amnezia" ? role : null;
        var proofs = bindings?.ToArray();
        var document = new FederationReplicaDocument(hash, Role: explicitRole, PublicProfiles: profiles, TransportProofs: proofs);
        if (!FederationReplicaSync.ValidPublicDocument(document))
        {
            throw new InvalidDataException("A federated public configuration exceeds the export limit.");
        }

        return document;
    }

    private static bool CanExport(TunnelClient client, ServerConfig endpoint, string role, bool publicOnly) =>
        publicOnly ? EligiblePublic(client, endpoint, role) : Eligible(client, endpoint, role);

    internal static bool Eligible(TunnelClient client, ServerConfig endpoint, string role = "subscriptions") =>
        EligibleClient(client, endpoint, role) && Curve25519.IsKey(client.PrivateKey);

    internal static bool EligiblePublic(TunnelClient client, ServerConfig endpoint, string role = "subscriptions") =>
        EligibleClient(client, endpoint, role) && Curve25519.IsKey(client.PublicKey) && client.Address.Count > 0
        && !RepeatsSecret(client.PublicKey, client, endpoint) && !RepeatsSecret(endpoint.PublicKey, client, endpoint);

    private static bool EligibleClient(TunnelClient client, ServerConfig endpoint, string role) =>
        client.IsEnabled && endpoint.IsEnabled && client.ConfigId == endpoint.Id
        && (role == "amnezia" || ClientRules.IsSubscription(client.SubscriptionId))
        && EligibleHost(endpoint.Host) && Curve25519.IsKey(endpoint.PublicKey) && endpoint.ListenPort is > 0 and <= 65535;

    private static bool RepeatsSecret(string key, TunnelClient client, ServerConfig endpoint) =>
        key == client.PrivateKey || key == client.PresharedKey || key == endpoint.PrivateKey
        || key == endpoint.PresharedKey || key == endpoint.Obfuscation.HeaderProtectionKey;

    internal static bool EligibleHost(string host) => FederationReplicaFormat.EligibleHost(host);

    internal static bool ValidBody(string? body) => FederationReplicaFormat.ValidBody(body);

    internal static string? Link(string? body) => FederationReplicaFormat.Link(body);

    private static bool Matches(TunnelClient item, byte[] fingerprint) =>
        CryptographicOperations.FixedTimeEquals(fingerprint, RefreshTokenStore.Fingerprint(item.SubscriptionId));

    private static void AddCurrent(List<FederationReplicaDocument> destination, IEnumerable<FederationReplicaDocument> outgoing, IEnumerable<byte[]> hashes)
    {
        var allowed = hashes.Select(hash => Base64Url.EncodeToString(hash)).ToHashSet(StringComparer.Ordinal);
        destination.AddRange(outgoing.Where(item => allowed.Contains(item.TokenHash)));
    }
}
