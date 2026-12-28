using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

public sealed record FederationServiceResult(string Role, DateTimeOffset? LastSuccessAt = null,
    string? Error = null, int? Subscriptions = null, int? Profiles = null);

public sealed partial class FederationStore
{
    private static FederationServiceResult[] ReadServices(FederationPeerEntity peer) =>
        peer.ServicesJson is { } json ? JsonSerializer.Deserialize<FederationServiceResult[]>(json, FederationPeerPolicy.Json) ?? [] : [];

    public Task RecordServicesAsync(Guid peerId, string linkId, long policyRevision, long? exchangeRevision,
        FederationServiceResult[] results, CancellationToken ct, DateTimeOffset? replicaAttempt = null) =>
        _db.AloneAsync(async () =>
        {
            var link = Link(peerId, linkId, policyRevision)
                .Where(row => !exchangeRevision.HasValue || row.ReceiveRevision == exchangeRevision);
            if (await link.AsNoTracking().SingleOrDefaultAsync(ct).ConfigureAwait(false) is not { } peer)
            {
                return;
            }

            var services = ReadServices(peer).ToDictionary(item => item.Role);
            foreach (var result in results)
            {
                if (services.TryGetValue(result.Role, out var previous) && result.LastSuccessAt is null)
                {
                    if (replicaAttempt is { } started && (previous.LastSuccessAt > started || previous.Error == "service-unavailable")
                        || previous.Error == "replica-failed" && result.Error is null)
                    {
                        continue;
                    }

                    services[result.Role] = previous with { Error = result.Error };
                }
                else
                {
                    services[result.Role] = result;
                }
            }

            await WriteServicesAsync(link, services.Values, ct).ConfigureAwait(false);
        }, ct);

    private static Task WriteServicesAsync(IQueryable<FederationPeerEntity> link,
        IEnumerable<FederationServiceResult> results, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(results, FederationPeerPolicy.Json);
        return link.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ServicesJson, json), ct);
    }

    private Task RecordReceivedCopiesAsync(FederationPeerEntity peer, string linkId, string[] roles,
        FederationReplica[] accepted, DateTimeOffset now, CancellationToken ct)
    {
        var services = ReadServices(peer).ToDictionary(item => item.Role);
        foreach (var role in roles)
        {
            var copies = accepted.Where(item => item.Role == role).ToArray();
            var previous = services.GetValueOrDefault(role);
            var error = previous?.Error == "service-unavailable" ? previous.Error : null;
            services[role] = new FederationServiceResult(role, error is null ? now : previous?.LastSuccessAt,
                error, role == "subscriptions" ? copies.Length : null, copies.Sum(item => item.ProfileCount));
        }

        return WriteServicesAsync(Link(peer.Id, linkId, peer.PolicyRevision), services.Values, ct);
    }
}
