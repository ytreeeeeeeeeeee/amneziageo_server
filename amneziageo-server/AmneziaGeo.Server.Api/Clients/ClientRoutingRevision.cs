using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Routing.Route;
using AmneziaGeo.Server.Routing.Outbound;
using AmneziaGeo.Server.Routing.Template;

namespace AmneziaGeo.Server.Api.Clients;

public sealed class ClientRoutingRevision
{
    private readonly (HashSet<string>? Inbounds, bool Common, string Revision)[] _legs;
    private readonly Dictionary<string, int[]> _personal;
    private readonly ConcurrentDictionary<(string Interface, int[] Personal), string[]> _applies = new();
    private readonly IReadOnlyDictionary<long, string> _templates;
    private readonly string _resolver;

    /// <summary>
    /// ctor
    /// </summary>
    public ClientRoutingRevision(RoutePlan plan, IReadOnlyList<ClientTemplate> templates, IReadOnlyList<RoutingPreset> presets)
    {
        _resolver = Hash(new { plan.Dns.IsEnabled, plan.Dns.Port, plan.Dns.Listen, plan.Dns.FilesMode, plan.Dns.FilesDns, plan.HostDns });
        var active = plan.Legs.Where(leg => leg.Rule.IsEnabled).ToArray();
        _legs = active.Select(leg =>
        {
            var inbounds = leg.Rule.Inbounds.Count == 0 ? null : leg.Rule.Inbounds.ToHashSet(StringComparer.Ordinal);
            return (inbounds, leg.Rule.Clients.Count == 0, Leg(leg, plan.Ways));
        }).ToArray();
        _personal = Personal(active);
        var lists = presets.ToDictionary(preset => preset.Id, preset => Hash(new
        {
            preset.Uid, preset.Name, preset.Proxy, preset.Direct, preset.Block, preset.AllUdp, preset.Full,
            preset.IsDefault, preset.ReadOnly,
        }));
        _templates = templates.ToDictionary(template => template.Id, template => Hash(new
        {
            template.Entries,
            AllowedIps = template.AllowedIps.Order(StringComparer.Ordinal),
            template.Dns,
            template.DnsMode,
            template.StandIns,
            template.RoutingDns,
            template.PresetsOnly,
            Presets = template.Presets.Select(id => lists.GetValueOrDefault(id)),
        }));
    }

    public string Of(TunnelClient client, ServerConfig endpoint) => Hash(new
    {
        client.Address,
        client.Dns,
        client.DnsMode,
        Interface = new { endpoint.Name, endpoint.Address, endpoint.Host, endpoint.ListenPort, endpoint.ServicesPort, endpoint.Dns, endpoint.AllowedIps },
        Template = _templates.GetValueOrDefault(client.TemplateId ?? 0),
        Resolver = _resolver,
        Rules = Rules(client.Name, endpoint.Name),
    });

    private string[] Rules(string client, string inbound)
    {
        var personal = _personal.GetValueOrDefault(client) ?? Array.Empty<int>();
        return _applies.GetOrAdd((inbound, personal), static (key, legs) =>
        {
            var revisions = new List<string>();
            for (var index = 0; index < legs.Length; index++)
            {
                var (inbounds, common, revision) = legs[index];
                if ((common || Array.BinarySearch(key.Personal, index) >= 0)
                    && (inbounds is null || inbounds.Contains(key.Interface)))
                {
                    revisions.Add(revision);
                }
            }

            return [.. revisions];
        }, _legs);
    }

    private static Dictionary<string, int[]> Personal(IReadOnlyList<RouteLeg> legs)
    {
        var positions = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < legs.Count; index++)
        {
            foreach (var name in legs[index].Rule.Clients.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!positions.TryGetValue(name, out var named))
                {
                    named = [];
                    positions.Add(name, named);
                }

                named.Add(index);
            }
        }

        var groups = new Dictionary<string, int[]>(StringComparer.Ordinal);
        return positions.ToDictionary(pair => pair.Key, pair =>
        {
            var key = string.Join(",", pair.Value);
            if (!groups.TryGetValue(key, out var ordered))
            {
                ordered = pair.Value.ToArray();
                groups.Add(key, ordered);
            }

            return ordered;
        }, StringComparer.OrdinalIgnoreCase);
    }

    private static string Leg(RouteLeg leg, RouteWays ways)
    {
        var rule = leg.Rule;
        var name = rule.Outbound.Trim();
        var group = rule.Action == RouteAction.Out && ways.Outbound(name) is null ? ways.Balancer(name) : null;
        var members = rule.Action == RouteAction.Out ? group?.Members ?? [name] : [];
        var paths = members.Select(ways.Outbound).OfType<OutboundConfig>();
        return Hash(new
        {
            rule.Action,
            rule.Outbound,
            rule.ProxyChoice,
            rule.Protocol,
            rule.Ports,
            rule.SourcePorts,
            rule.Targets,
            rule.Dns,
            DnsMembers = rule.DnsMembers.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            Criteria = rule.Criteria.Select(criterion => new
            {
                criterion.DefaultKey, criterion.Targets, criterion.DnsMode, criterion.Dns,
                Members = criterion.DnsMembers.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            }),
            IPv4 = leg.Cidrs4.Order(StringComparer.Ordinal),
            IPv6 = leg.Cidrs6.Order(StringComparer.Ordinal),
            Domains = leg.Domains.OrderBy(domain => domain.Kind).ThenBy(domain => domain.Value, StringComparer.Ordinal),
            Group = group is null ? null : new
            {
                group.IsEnabled, group.Strategy, group.Members, group.Dns,
                Proxies = group.ProxyChoices.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            },
            Paths = paths.Select(path => new
            {
                path.Name, path.IsEnabled, path.Kind, path.Dns, path.ClosePrivate,
                path.InterfaceName, path.SupportsIpv4, path.SupportsIpv6,
                Host = (path as AwgOutboundConfig)?.Host,
                Port = (path as AwgOutboundConfig)?.Port,
                Address = (path as AwgOutboundConfig)?.Address,
                Gateway4 = (path as InterfaceOutboundConfig)?.Gateway4,
                Gateway6 = (path as InterfaceOutboundConfig)?.Gateway6,
            }),
        });
    }

    private static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
