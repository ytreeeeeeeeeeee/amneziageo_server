using System.Text.Json;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Outbound;
using AmneziaGeo.Server.Routing.Route;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

internal sealed class LinkedPaths(AppDbContext db)
{
    internal async Task<IReadOnlyList<OutboundConfig>> ResolveAsync(IReadOnlyList<OutboundConfig> outbounds, CancellationToken ct)
    {
        var names = outbounds.Where(one => OutboundKind.IsAwg(one.Kind)).Select(one => one.Name).ToArray();
        if (names.Length == 0)
        {
            return outbounds;
        }

        var uses = (await UsesAsync(names, 0, 0, ct).ConfigureAwait(false)).ToLookup(one => one.Way, StringComparer.Ordinal);
        return [.. outbounds.Select(one =>
        {
            var choices = uses[one.Name].Select(use => Effective(use.Choice, one.Discovery, one.Kind)).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            return choices.Length switch
            {
                0 => one,
                1 => one with { UsageProxy = choices[0] },
                _ => one with { UsageProxy = OutboundConfig.ConflictingProxy },
            };
        })];
    }

    internal Task<RouteFault?> CheckAsync(RouteRule rule, RouteRule? held, CancellationToken ct)
    {
        if (rule.Action != RouteAction.Out)
        {
            return Task.FromResult<RouteFault?>(null);
        }

        var next = new PathUse(rule.Outbound, rule.ProxyChoice);
        var previous = held?.Action == RouteAction.Out ? new PathUse(held.Outbound, held.ProxyChoice) : null;
        return CheckAsync([next], previous is null ? [] : [previous], rule.IsEnabled, held?.Id ?? 0, 0, ct);
    }

    internal Task<RouteFault?> CheckAsync(Balancer balancer, Balancer? held, CancellationToken ct)
    {
        if (balancer.ProxyChoices.Keys.Any(name => !balancer.Members.Contains(name, StringComparer.Ordinal)))
        {
            return Task.FromResult<RouteFault?>(new RouteFault("outbound-proxy-unavailable", "a proxy must belong to a balancer member"));
        }

        var next = balancer.Members.Select(name => new PathUse(name, balancer.ProxyChoices.GetValueOrDefault(name))).ToArray();
        var previous = held?.Members.Select(name => new PathUse(name, held.ProxyChoices.GetValueOrDefault(name))).ToArray();
        return CheckAsync(next, previous ?? [], balancer.IsEnabled, 0, held?.Id ?? 0, ct);
    }

    private async Task<RouteFault?> CheckAsync(IReadOnlyList<PathUse> next, IReadOnlyList<PathUse> previous, bool enabled,
        long rule, long balancer, CancellationToken ct)
    {
        var names = next.Select(one => one.Way).Distinct(StringComparer.Ordinal).ToArray();
        var ways = await db.Outbounds.AsNoTracking().Where(one => names.Contains(one.Name))
            .Select(one => new { one.Name, one.Kind, one.DiscoveryJson }).ToDictionaryAsync(one => one.Name, ct).ConfigureAwait(false);
        var other = enabled
            ? (await UsesAsync(names, rule, balancer, ct).ConfigureAwait(false)).ToLookup(one => one.Way, StringComparer.Ordinal)
            : Enumerable.Empty<PathUse>().ToLookup(one => one.Way, StringComparer.Ordinal);

        foreach (var use in next)
        {
            if (!ways.TryGetValue(use.Way, out var outbound) || !OutboundKind.IsAwg(outbound.Kind))
            {
                if (use.Choice is not null)
                {
                    return Unavailable(use.Way);
                }
                continue;
            }

            var discovery = OutboundStore.ReadDiscovery(outbound.DiscoveryJson);
            if (!previous.Contains(use) && use.Choice is { Length: > 0 } id
                && (id == OutboundConfig.ConfiguredProxy ? outbound.Kind != OutboundKind.Ws
                    : !discovery.Offers.Any(offer => offer.Id == id && offer.Compatible)))
            {
                return Unavailable(use.Way);
            }

            var wanted = Effective(use.Choice, discovery, outbound.Kind);
            if (other[use.Way].Any(one => Effective(one.Choice, discovery, outbound.Kind) != wanted))
            {
                return new RouteFault("outbound-proxy-conflict", $"'{use.Way}' is already used with a different proxy choice");
            }
        }

        return null;
    }

    private async Task<List<PathUse>> UsesAsync(string[] names, long rule, long balancer, CancellationToken ct)
    {
        var routes = await db.Rules.AsNoTracking().Where(one => one.Id != rule && one.IsEnabled
                && one.Action == RouteAction.Out && names.Contains(one.Outbound))
            .Select(one => new PathUse(one.Outbound, one.ProxyChoice)).ToListAsync(ct).ConfigureAwait(false);
        var groups = await db.Balancers.AsNoTracking().Where(one => one.Id != balancer && one.IsEnabled)
            .Select(one => new { one.Members, one.ProxyChoices }).ToListAsync(ct).ConfigureAwait(false);
        var wanted = names.ToHashSet(StringComparer.Ordinal);
        foreach (var row in groups)
        {
            var choices = ReadChoices(row.ProxyChoices);
            foreach (var name in row.Members.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(wanted.Contains))
            {
                routes.Add(new PathUse(name, choices.GetValueOrDefault(name)));
            }
        }

        return routes;
    }

    internal static Dictionary<string, string> ReadChoices(string text) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(text) ?? [];

    internal static string WriteChoices(IReadOnlyDictionary<string, string> choices) => JsonSerializer.Serialize(choices);

    private static string Effective(string? choice, OutboundDiscovery discovery, string kind) =>
        choice ?? discovery.Active ?? (kind == OutboundKind.Ws ? OutboundConfig.ConfiguredProxy : string.Empty);

    private static RouteFault Unavailable(string way) =>
        new("outbound-proxy-unavailable", $"the proxy cannot be used for '{way}'");

    private sealed record PathUse(string Way, string? Choice);
}
