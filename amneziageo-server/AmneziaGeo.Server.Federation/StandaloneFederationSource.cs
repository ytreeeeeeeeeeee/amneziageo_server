using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Subscriptions;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed class StandaloneFederationSource(
    StandaloneFederationOptions options, SubscriptionSettings listener, SubscriptionPublications publications, StandaloneFederationGrants grants)
    : IFederationCatalogSource, IFederationAvailability, IFederationReplicaSource
{
    Task<string[]> IFederationAvailability.ReadAsync(CancellationToken ct) =>
        Task.FromResult<string[]>(FederationProtocol.Known(options.Role) ? [options.Role] : []);

    Task<FederationCatalog[]> IFederationCatalogSource.ReadAsync(IEnumerable<string> roles, CancellationToken ct) =>
        Task.FromResult(roles.Select(role => role == options.Role && options.IsEnabled
            ? new FederationCatalog(role, true, [new FederationCatalogItem("service", Port: listener.Port)])
            : new FederationCatalog(role, false, [])).ToArray());

    public async Task<FederationReplicaDocument[]> BuildAsync(FederationExchangeState state, int version, CancellationToken ct)
    {
        if (state.Credentials is not { } link || !options.IsEnabled
            || !FederationReplicaSync.SupportsPublic(version) || options.Role != "subscriptions")
        {
            return [];
        }

        var full = FederationReplicaSync.CanSendOriginals(state, options.Role);
        var publicOnly = FederationReplicaSync.CanSendPublic(state, options.Role);
        var rows = await ReadGrantsAsync(state.Peer.Id, link.LinkId, full, publicOnly, ct).ConfigureAwait(false);
        var documents = new List<FederationReplicaDocument>(rows.Length);
        foreach (var grant in rows)
        {
            var publication = await publications.ReadPublicationAsync(grant.PublicationId, ct).ConfigureAwait(false);
            if (publication is not { IsEnabled: true, Configs.Count: > 0 })
            {
                continue;
            }

            var document = Document(grant.TokenHash, publication, grant.PublicOnly);
            if (document is null)
            {
                throw new InvalidDataException("A federated publication contains an invalid or oversized configuration.");
            }

            documents.Add(document);
        }

        if (documents.Count == 0)
        {
            return [];
        }

        var current = await ReadGrantsAsync(state.Peer.Id, link.LinkId, full, publicOnly, ct).ConfigureAwait(false);
        var allowed = current.Select(item => item.TokenHash).ToHashSet(StringComparer.Ordinal);
        return [.. documents.Where(item => allowed.Contains(item.TokenHash))];
    }

    private async Task<StandaloneFederationGrant[]> ReadGrantsAsync(
        Guid peerId, string linkId, bool full, bool publicOnly, CancellationToken ct)
    {
        var originals = full ? await grants.ReadAsync(peerId, linkId, ct).ConfigureAwait(false) : [];
        var views = publicOnly ? await grants.ReadAsync(peerId, linkId, ct, publicOnly: true).ConfigureAwait(false) : [];
        return [.. originals, .. views];
    }

    internal static FederationReplicaDocument? Document(
        string tokenHash, SubscriptionPublication publication, bool publicOnly)
    {
        if (publicOnly)
        {
            if (publication.Configs.Count is < 1 or > FederationStore.MaxReplicaMembers)
            {
                return null;
            }

            var profiles = new List<FederationPublicProfile>(publication.Configs.Count);
            foreach (var item in publication.Configs)
            {
                if (FederationPublicProfile.FromLink(item.MemberId, item.Link) is not { } profile)
                {
                    return null;
                }

                profiles.Add(profile);
            }

            var document = new FederationReplicaDocument(tokenHash, null, PublicProfiles: [.. profiles]);
            return FederationReplicaSync.ValidPublicDocument(document) ? document : null;
        }

        var feed = new ClientFeed(publication.Configs.Select(item => item.Link).ToArray(), 0, 0, 0);
        var members = publication.Configs.Select(item => item.MemberId).ToArray();
        return FederationReplicaFormat.Links(feed.Body, members) is null ? null
            : new FederationReplicaDocument(tokenHash, feed.Body, members);
    }
}
