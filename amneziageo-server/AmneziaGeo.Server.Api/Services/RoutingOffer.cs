using AmneziaGeo.Server.Api.Clients;

namespace AmneziaGeo.Server.Api.Services;

public sealed record RoutingFeature(string? Revision, int Port, IReadOnlyList<string> From);

public sealed class RoutingOffer(ClientRoutingUpdates? updates = null) : IHelloFeature
{
    public string Name => FeatureNames.Routing;

    public ValueTask<object?> OfferAsync(HelloPeer peer, CancellationToken ct)
    {
        if (updates is null)
        {
            return ValueTask.FromResult<object?>(null);
        }

        var from = DisconnectSignal.Sources(peer.Endpoint);
        var canListen = from.Count > 0 && DisconnectSignal.Target(peer.Client) is not null;
        return ValueTask.FromResult<object?>(new RoutingFeature(
            updates.Revision(peer.Client), canListen ? DisconnectSignal.Port : 0, canListen ? from : []));
    }
}
