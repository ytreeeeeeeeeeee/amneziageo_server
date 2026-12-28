using AmneziaGeo.Server.Awg.Config;

namespace AmneziaGeo.Server.Awg.Client;

public sealed record InboundAccessPolicy
{
    public bool Inherit { get; init; }

    public bool All { get; init; }

    public bool Interface { get; init; }

    public bool Server { get; init; }

    public IReadOnlyList<long> Clients { get; init; } = [];

    public static string? Check(InboundAccessPolicy? policy, bool inherited)
    {
        if (policy is null)
        {
            return null;
        }

        if (policy.Clients is null || policy.Clients.Count > 4096 || policy.Clients.Any(id => id <= 0)
            || policy.Clients.Distinct().Count() != policy.Clients.Count)
        {
            return "allowed clients must contain distinct positive identifiers, at most 4096";
        }

        if (policy.Inherit && (!inherited || policy.All || policy.Interface || policy.Server || policy.Clients.Count > 0))
        {
            return "inherited access cannot contain its own sources";
        }

        return policy.All && (policy.Interface || policy.Server || policy.Clients.Count > 0)
            ? "access for everyone cannot contain individual sources" : null;
    }

    public static InboundAccessPolicy? Upgrade(ClientInbound mode, bool inherited) => mode switch
    {
        ClientInbound.Off => new(),
        ClientInbound.Server => new() { Server = true },
        ClientInbound.Endpoint when inherited => new() { Inherit = true },
        _ => null,
    };

    public static InboundAccessPolicy? Taken(TunnelClient client, ServerConfig config) =>
        client.InboundAccess is { Inherit: true }
            || client.InboundAccess is null && client.Inbound == ClientInbound.Endpoint
                ? config.InboundAccess : client.InboundAccess;

    public static ClientInbound Legacy(TunnelClient client, ServerConfig config) =>
        client.InboundAccess is { Inherit: true } ? config.Inbound : InboundName.Taken(client.Inbound, config.Inbound);

    public bool Allows(TunnelClient source, TunnelClient target) =>
        source.Id != target.Id && (All || Interface && source.ConfigId == target.ConfigId || Clients.Contains(source.Id));
}
