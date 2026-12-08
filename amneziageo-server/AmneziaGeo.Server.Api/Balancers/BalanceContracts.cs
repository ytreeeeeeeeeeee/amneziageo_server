using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Outbound;
using AmneziaGeo.Server.Routing.Route;
using AmneziaGeo.Server.Api.Rules;

namespace AmneziaGeo.Server.Api.Balancers;

/// <summary>
/// What the host carries for one outbound a balancer picks from.
/// </summary>
public sealed record BalanceMemberBody(string Name, bool IsKnown, bool IsEnabled, bool IsAlive, uint Mark);

/// <summary>
/// What the host carries for one balancer.
/// </summary>
public sealed record BalanceStateBody(bool IsLive, IReadOnlyList<BalanceMemberBody> Members)
{
    public string? Preferred { get; init; }
}

/// <summary>
/// One balancer as the panel reads it.
/// </summary>
public sealed record BalanceResponse(
    long Id,
    string Name,
    int Position,
    bool IsEnabled,
    string Strategy,
    IReadOnlyList<string> Members,
    BalanceStateBody State,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc)
{
    public IReadOnlyList<string> Dns { get; init; } = [];
    public IReadOnlyDictionary<string, string> ProxyChoices { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// The settings a balancer is added or changed with.
/// </summary>
public sealed record BalanceRequest(
    string? Name,
    bool IsEnabled,
    string? Strategy,
    IReadOnlyList<string>? Members,
    IReadOnlyList<long>? Rules = null,
    IReadOnlyList<string>? Dns = null,
    IReadOnlyList<RouteLink>? RuleLinks = null,
    IReadOnlyDictionary<string, string>? ProxyChoices = null);

/// <summary>
/// Whether a balancer is on.
/// </summary>
public sealed record BalanceSwitchRequest(bool? On);

/// <summary>
/// Turns balancers into what the panel reads and back.
/// </summary>
public static class BalanceAnswers
{
    private static readonly char[] Breaks = [',', ' ', '\t', '\n', '\r'];

    /// <summary>
    /// Returns one balancer with what the host carries for the outbounds it picks from.
    /// </summary>
    public static BalanceResponse Balancer(
        Balancer balancer,
        IReadOnlyList<OutboundConfig> outbounds,
        IReadOnlyList<OutboundState> states)
    {
        ArgumentNullException.ThrowIfNull(balancer);
        ArgumentNullException.ThrowIfNull(outbounds);
        ArgumentNullException.ThrowIfNull(states);

        var members = balancer.Members.Select(name => Member(name, outbounds, states)).ToArray();

        var live = members.Where(one => one.IsAlive).Select(one => outbounds.Single(way => way.Name == one.Name)).ToArray();
        var preferred = balancer.IsEnabled && balancer.Strategy == BalanceStrategy.Best && live.Length > 0
            ? new RouteWays(outbounds, [], null) { Latencies = RouteApplier.Latencies(states) }.Preferred(balancer, live).Name
            : null;

        return new BalanceResponse(
            balancer.Id,
            balancer.Name,
            balancer.Position,
            balancer.IsEnabled,
            balancer.Strategy,
            balancer.Members,
            new BalanceStateBody(balancer.IsEnabled && live.Length > 0, members) { Preferred = preferred },
            balancer.CreatedUtc,
            balancer.UpdatedUtc) { Dns = balancer.Dns, ProxyChoices = balancer.ProxyChoices };
    }

    /// <summary>
    /// Returns what a request asks a balancer to become.
    /// </summary>
    public static Balancer Draft(BalanceRequest request, Balancer? held = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var members = Clean(request.Members);
        var choices = request.ProxyChoices ?? held?.ProxyChoices;
        return new Balancer
        {
            Name = (request.Name ?? string.Empty).Trim(),
            IsEnabled = request.IsEnabled,
            Strategy = (request.Strategy ?? BalanceStrategy.Priority).Trim(),
            Members = members,
            ProxyChoices = choices is null ? new Dictionary<string, string>() : choices
                .Where(one => members.Contains(one.Key, StringComparer.Ordinal))
                .ToDictionary(one => one.Key, one => one.Value, StringComparer.Ordinal),
            Dns = request.Dns is null ? held?.Dns ?? [] : Clean(request.Dns),
        };
    }

    private static BalanceMemberBody Member(
        string name,
        IReadOnlyList<OutboundConfig> outbounds,
        IReadOnlyList<OutboundState> states)
    {
        var at = -1;
        for (var index = 0; index < outbounds.Count; index++)
        {
            if (string.Equals(outbounds[index].Name, name, StringComparison.Ordinal))
            {
                at = index;
                break;
            }
        }

        if (at < 0)
        {
            return new BalanceMemberBody(name, false, false, false, 0);
        }

        var outbound = outbounds[at];
        var alive = outbound.IsEnabled && at < states.Count && states[at].Carries;

        return new BalanceMemberBody(name, true, outbound.IsEnabled, alive, outbound.Mark);
    }

    private static IReadOnlyList<string> Clean(IReadOnlyList<string>? values) =>
    [
        .. (values ?? [])
            .SelectMany(value => value.Split(Breaks, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    ];
}
