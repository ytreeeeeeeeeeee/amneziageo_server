using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;

namespace AmneziaGeo.Server.Routing.Host;

public static class InboundSources
{
    public static IReadOnlyList<TunnelClient> Clients(InboundAccessPolicy policy, TunnelClient target,
        IReadOnlyList<ServerConfig> configs, IReadOnlyList<TunnelClient> clients) =>
        [.. clients.Where(one => one.IsEnabled && policy.Allows(one, target)
            && configs.Any(config => config.Id == one.ConfigId && config.IsEnabled))];

    public static IReadOnlyList<string> Addresses(InboundAccessPolicy policy, TunnelClient target,
        IReadOnlyList<ServerConfig> configs, IReadOnlyList<TunnelClient> clients) =>
        [.. Clients(policy, target, configs, clients).SelectMany(one => Points(one.Address))
            .Concat(policy.Server || policy.All ? Points(configs.Where(one => one.IsEnabled).SelectMany(one => one.Address)) : [])
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private static IEnumerable<string> Points(IEnumerable<string> addresses) => addresses
        .Select(one => AwgAllowedIp.TryParse(one, out var range) ? range.Address.ToString() : null)
        .OfType<string>();
}
