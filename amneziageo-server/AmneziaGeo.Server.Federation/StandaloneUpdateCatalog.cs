using AmneziaGeo.Server.Updates;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed class StandaloneUpdateCatalog(ReleaseStore releases, ILogger<StandaloneUpdateCatalog> logger)
    : IFederationCatalogSource, IFederationAvailability
{
    Task<string[]> IFederationAvailability.ReadAsync(CancellationToken ct) => Task.FromResult<string[]>(["updates"]);

    Task<FederationCatalog[]> IFederationCatalogSource.ReadAsync(IEnumerable<string> roles, CancellationToken ct)
    {
        if (!roles.Contains("updates", StringComparer.Ordinal))
        {
            return Task.FromResult<FederationCatalog[]>([]);
        }

        var items = ReadLocal(ct, forExchange: true);
        return Task.FromResult<FederationCatalog[]>([new FederationCatalog("updates", items is not null, items ?? []) { LinkedOnly = releases.LinkedOnly || releases.HasDownloadToken }]);
    }

    internal FederationPeerAnswer[] Compare(FederationPeerAnswer[] peers, CancellationToken ct)
    {
        var local = peers.Any(peer => peer.Exchange.Catalogs.Any(catalog => catalog.Role == "updates" && catalog.Items.Length > 0))
            ? ReadLocal(ct, forExchange: false) : [];
        return [.. peers.Select(peer => peer with
        {
            UpdateComparison = local is not null && peer.Exchange.Catalogs.SingleOrDefault(catalog => catalog.Role == "updates") is { } updates
                ? FederationUpdateCatalog.Compare(local, updates.Items) : [],
        })];
    }

    private FederationCatalogItem[]? ReadLocal(CancellationToken ct, bool forExchange)
    {
        try
        {
            return FederationUpdateCatalog.ReadReleases(releases, ct, forExchange);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The client release catalog is unavailable");
            return null;
        }
    }
}
