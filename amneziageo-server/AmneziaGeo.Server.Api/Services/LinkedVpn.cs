using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Traffic;

namespace AmneziaGeo.Server.Api.Services;

internal sealed record LinkedVpnEntry(Guid Server, string Id, FederationPublicProfile Profile);
internal sealed record LinkedVpnList(long Revision, LinkedVpnEntry[] Entries);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record VpnTransportRequest(Guid Issuer, string Id, long Member, long Revision, string Digest,
    FederationSignedMessage Proof);

internal sealed record VpnTransportAnswer(string PresharedKey, IReadOnlyDictionary<string, string> Obfuscation, string Digest);

internal static class LinkedVpn
{
    internal const string Feature = "linkedVpn";
    private const int MaxBytes = 256 * 1024;

    internal static async Task<LinkedVpnEntry?> ReadAsync(IServiceProvider provider, FederationExchangeState state,
        LinkedNode[] nodes, string clientKey, DateTimeOffset now, ILogger logger, CancellationToken ct)
    {
        if (state.Credentials is not { } link || state.Error == "unauthorized"
            || !state.Policy.Roles.Any(role => role is { Role: "amnezia", ReceiveCatalog: true, ReceiveReplicas: true, ServeReplicas: true }))
        {
            return null;
        }

        var store = provider.GetRequiredService<FederationStore>();
        var rows = await store.PublicVpnReplicasAsync(state.Peer.Id, link.LinkId, state.Policy.Revision,
            now - FederationReplicaSync.CacheLifetime, ct).ConfigureAwait(false);
        var found = default(LinkedVpnEntry);
        foreach (var row in rows)
        {
            var protection = provider.GetRequiredService<FederationReplicaProtection>();
            if (FederationReplicaDelivery.ReadCached(row, protection, logger) is not { PublicProfiles: [var profile] } document
                || !FederationReplicaSync.ValidPublicDocument(document) || profile.ClientPublicKey != clientKey
                || LinkedProfileAccess.VerifiedStamp(profile, "amnezia", state,
                    provider.GetRequiredService<FederationSignatures>(), now) is not { } stamp)
            {
                continue;
            }

            var id = stamp.Vpn.ToString(CultureInfo.InvariantCulture);
            if (!nodes.Any(node => node.Server == state.Peer.Id && node.Role == "amnezia" && node.Id == id
                && node.Host == profile.Host && node.Port == profile.Port && node.Expires > now.UtcTicks))
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = new LinkedVpnEntry(state.Peer.Id, id, profile);
        }

        return found;
    }

    internal static LinkedVpnList List(long revision, LinkedNode[] nodes, IEnumerable<LinkedVpnEntry> candidates)
    {
        var entries = new List<LinkedVpnEntry>();
        var remaining = MaxBytes;
        foreach (var candidate in candidates)
        {
            if (!nodes.Any(node => node.Role == "amnezia" && node.Server == candidate.Server && node.Id == candidate.Id))
            {
                continue;
            }

            var size = JsonSerializer.SerializeToUtf8Bytes(candidate, FederationProtocol.Json).Length;
            if (size <= remaining)
            {
                entries.Add(candidate);
                remaining -= size;
            }
        }

        return new LinkedVpnList(revision, [.. entries]);
    }
}

internal sealed class LinkedVpnTransport(FederationStore store, FederationSignatures signatures, SubscriptionFeed feed,
    IFederationAvailability availability, IFederationCatalogSource catalogs, TrafficLedger ledger, TimeProvider time)
{
    internal const string Feature = "vpnTransport";
    private const string Role = "amnezia";

    internal async Task<VpnTransportAnswer?> ReadAsync(HelloPeer peer, VpnTransportRequest request, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var client = peer.Client;
        var endpoint = peer.Endpoint;
        if (request.Issuer == Guid.Empty || request.Member != client.Id || request.Id != endpoint.Id.ToString(CultureInfo.InvariantCulture)
            || request.Revision < (now - FederationReplicaSync.CacheLifetime).UtcTicks
            || request.Revision > (now + FederationSignatures.MessageLifetime).UtcTicks
            || !FederationCatalogContract.FileDigest(request.Digest)
            || !FederationReplicaFeeds.EligiblePublic(client, endpoint, Role) || endpoint.UdpPrivate || ledger.IsSpent(client)
            || await store.FindExchangeAsync(request.Issuer, ct).ConfigureAwait(false) is not { Credentials: { } link } state
            || state.Error == "unauthorized" || request.Revision < state.Peer.PairedUtc.UtcTicks
            || !FederationReplicaSync.CanSendPublic(state, Role)
            || !state.Policy.Roles.Any(role => role.Role == Role && role.PublishToClients)
            || !await availability.HasAsync(Role, ct).ConfigureAwait(false))
        {
            return null;
        }

        var identity = await store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        if (request.Proof is null || request.Proof.SenderId != identity.ServerId
            || signatures.VerifyDocument<ProfileStamp>(request.Proof,
                Base64Url.DecodeFromChars(FederationSignatures.PublicKey(identity)), 2048) is not { } stamp
            || stamp.Revision != request.Revision || stamp.Digest != request.Digest
            || await feed.PublicReplicaAsync(endpoint, client, ct).ConfigureAwait(false) is not { } profile
            || stamp != LinkedProfileAccess.Stamp(identity.ServerId, Role, endpoint, client, profile, request.Revision))
        {
            return null;
        }

        var offered = await catalogs.ReadAsync([Role], ct).ConfigureAwait(false);
        if (!offered.Any(catalog => catalog.Role == Role && catalog.Available && catalog.Items.Any(item =>
                item.Id == request.Id && item.Address == profile.Host && item.Port == profile.Port))
            || await LinkedNodesOffer.GrantAsync(store, request.Issuer, link.LinkId, Role, peer, ct).ConfigureAwait(false) is null
            || await store.FindExchangeAsync(request.Issuer, ct).ConfigureAwait(false) is not { Credentials: { } currentLink } current
            || current.Error == "unauthorized" || current.Policy.Revision != state.Policy.Revision || currentLink.LinkId != link.LinkId)
        {
            return null;
        }

        return new VpnTransportAnswer(ClientText.Preshared(endpoint, client),
            ClientText.ObfuscationFields(endpoint.Obfuscation), stamp.Digest);
    }
}
