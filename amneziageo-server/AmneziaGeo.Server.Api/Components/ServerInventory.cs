using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Outbounds;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Outbound;

namespace AmneziaGeo.Server.Api.Components;

internal static class ServerInventory
{
    internal static async Task<IResult> PeersAsync(FederationStore store, CancellationToken ct)
    {
        var peers = await store.ListExchangeAsync(ct).ConfigureAwait(false);
        return Results.Ok(peers.Select(state => new
        {
            ServerId = state.Peer.Id,
            Address = new Uri(state.Peer.HttpsAddress).Authority,
            Roles = FederationSync.Roles(state),
            state.Link,
            Exchange = new { Enabled = state.Link.Status != "unsupported" || state.Credentials is not null, state.LastSuccessAt, state.Error },
        }).ToArray());
    }

    internal static async Task<IResult> TunnelsAsync(OutboundStore store, OutboundHost host, OutboundAnswers answers, CancellationToken ct)
    {
        var saved = await store.ListAsync(ct).ConfigureAwait(false);
        var links = saved.Where(item => item.Kind != OutboundKind.Local && item.ParentId is null).ToArray();
        var states = host.States(links);
        return Results.Ok(links.Select((item, index) => new
        {
            item.Id,
            item.Name,
            item.Kind,
            item.IsEnabled,
            item.Probe,
            State = states[index] is { } state ? answers.State(state) : null,
        }).ToArray());
    }
}
