using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Host;

namespace AmneziaGeo.Server.Api.Services;

public sealed record InboundAccessFeature(int Version, IReadOnlyList<string> Sources, string Error = "");

public sealed class InboundAccessOffer(IServiceScopeFactory scopes) : IHelloFeature
{
    public string Name => "inboundAccess";

    public async ValueTask<object?> OfferAsync(HelloPeer peer, CancellationToken ct)
    {
        var policy = InboundAccessPolicy.Taken(peer.Client, peer.Endpoint);
        if (policy is null)
        {
            return null;
        }

        using var scope = scopes.CreateScope();
        var configs = await scope.ServiceProvider.GetRequiredService<ConfigStore>().ListAsync(ct).ConfigureAwait(false);
        var clients = await scope.ServiceProvider.GetRequiredService<ClientStore>().ListAsync(ct).ConfigureAwait(false);
        var sources = InboundSources.Addresses(policy, peer.Client, configs, clients);
        return sources.Count <= 4096 ? new InboundAccessFeature(1, sources)
            : new InboundAccessFeature(1, [], "too-many-inbound-sources");
    }
}
