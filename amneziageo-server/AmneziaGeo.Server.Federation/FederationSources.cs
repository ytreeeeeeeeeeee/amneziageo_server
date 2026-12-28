using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Federation;

internal interface IFederationCatalogSource
{
    Task<FederationCatalog[]> ReadAsync(IEnumerable<string> roles, CancellationToken ct);
}

internal interface IFederationAvailability
{
    Task<string[]> ReadAsync(CancellationToken ct);

    async Task<bool> HasAsync(string role, CancellationToken ct) =>
        (await ReadAsync(ct).ConfigureAwait(false)).Contains(role, StringComparer.Ordinal);

    async Task<bool> SupportsAsync(FederationRole[] roles, CancellationToken ct)
    {
        var available = await ReadAsync(ct).ConfigureAwait(false);
        return roles.All(one => available.Contains(one.Role, StringComparer.Ordinal));
    }

    async Task<bool> AllowsEditAsync(FederationPeerPolicy current,
        FederationPeerPolicy requested, CancellationToken ct)
    {
        var installed = await ReadAsync(ct).ConfigureAwait(false);
        return requested.Roles.All(role => installed.Contains(role.Role, StringComparer.Ordinal)
            || current.Roles.Any(existing => existing.Role == role.Role && existing.Own == role.Own
                && (!role.SendCatalog || existing.SendCatalog)
                && (!role.PublishToClients || existing.PublishToClients)
                && (!role.ReceiveReplicas || existing.ReceiveReplicas)
                && (!role.ServeReplicas || existing.ServeReplicas)
                && (!role.AllowRecovery || existing.AllowRecovery)));
    }
}
