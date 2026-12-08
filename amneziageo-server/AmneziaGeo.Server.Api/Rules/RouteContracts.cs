using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Api.Rules;

/// <summary>
/// What the host carries for one rule.
/// </summary>
public sealed record RouteStateBody(
    bool IsLive,
    bool IsHeld,
    string Fault,
    string Message,
    uint Mark,
    int Ranges,
    int Names);

/// <summary>
/// One routing rule as the panel reads it.
/// </summary>
public sealed record RouteResponse(
    long Id,
    string Name,
    int Position,
    bool IsEnabled,
    string Action,
    string Outbound,
    IReadOnlyList<long> RuleIds,
    IReadOnlyList<string> Clients,
    IReadOnlyList<string> Inbounds,
    IReadOnlyList<string> Ports,
    IReadOnlyList<string> SourcePorts,
    string Protocol,
    RouteStateBody State,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc)
{
    public bool IsDefault { get; init; }

    public bool IsBundled { get; init; }
    public IReadOnlyList<TrafficRule> Criteria { get; init; } = [];
    public string? ProxyChoice { get; init; }
}

/// <summary>
/// The settings a rule is added or changed with, and the client addresses an older client still sends.
/// </summary>
public sealed record RouteRequest(
    string? Name,
    bool? IsEnabled,
    string? Action,
    string? Outbound,
    IReadOnlyList<long>? RuleIds,
    IReadOnlyList<string>? Ports,
    string? Protocol,
    IReadOnlyList<string>? Clients = null,
    IReadOnlyList<string>? Inbounds = null,
    IReadOnlyList<string>? SourcePorts = null,
    IReadOnlyList<string>? Sources = null,
    RouteCriterionRequest? Criterion = null,
    string? ProxyChoice = null);

public sealed record RouteCriterionRequest(
    IReadOnlyList<string>? Targets,
    string? DnsMode,
    IReadOnlyList<string>? Dns,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? DnsMembers = null);

/// <summary>
/// Which way a rule moves in the list, or the place it goes to, counting from one.
/// </summary>
public sealed record RouteMoveRequest(bool Up, int? To = null);

/// <summary>
/// The basic lists as the panel reads them.
/// </summary>
public sealed record RouteBasicResponse(
    IReadOnlyList<string> Direct,
    IReadOnlyList<string> Block,
    RouteStateBody DirectState,
    RouteStateBody BlockState,
    DateTimeOffset UpdatedUtc);

/// <summary>
/// The basic lists a request sets, keeping the one it stays silent about.
/// </summary>
public sealed record RouteBasicRequest(IReadOnlyList<string>? Direct, IReadOnlyList<string>? Block);

/// <summary>
/// The traffic the route tester is asked about.
/// </summary>
public sealed record RouteTestRequest(string? Target, int? Port, string? Protocol, string? Client, int? SourcePort);

/// <summary>
/// The rule that took the traffic in the answer of the route tester.
/// </summary>
public sealed record RouteTestRule(long Id, string Name, int Place, string Action, string Outbound);

/// <summary>
/// One outbound the traffic may leave through in the answer of the route tester.
/// </summary>
public sealed record RouteTestMember(string Name, bool IsEnabled, bool Carries, bool IsPicked);

/// <summary>
/// The way out of the rule that took the traffic.
/// </summary>
public sealed record RouteTestExit(string Name, bool IsGroup, string Strategy, IReadOnlyList<RouteTestMember> Members);

/// <summary>
/// Where the rules send the traffic asked about.
/// </summary>
public sealed record RouteTestResponse(
    string Verdict,
    string Guard,
    string Name,
    IReadOnlyList<string> Addresses,
    string Inbound,
    IReadOnlyList<string> Sources,
    RouteTestRule? Rule,
    RouteTestExit? Exit,
    IReadOnlyList<RouteStep> Steps)
{
    /// <summary>Independent decisions for every resolved destination; the top-level decision describes the first one.</summary>
    public IReadOnlyList<RouteTestAddress> Results { get; init; } = [];
}

/// <summary>The route decision for one resolved destination address.</summary>
public sealed record RouteTestAddress(
    string Address,
    string Verdict,
    string Guard,
    RouteTestRule? Rule,
    RouteTestExit? Exit,
    IReadOnlyList<RouteStep> Steps);

/// <summary>
/// Whether a rule is on.
/// </summary>
public sealed record RouteSwitchRequest(bool? On);

/// <summary>
/// The rules as the host takes them.
/// </summary>
public sealed record RulesetResponse(string Text);

/// <summary>
/// Turns rules into what the panel reads and back.
/// </summary>
public static class RouteAnswers
{
    private static readonly char[] Breaks = [',', ' ', '\t', '\n', '\r'];

    /// <summary>
    /// Returns one rule with what the host carries for it.
    /// </summary>
    public static RouteResponse Rule(RouteRule rule, RouteLeg? leg)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return new RouteResponse(
            rule.Id,
            rule.Name,
            rule.Position,
            rule.IsEnabled,
            rule.Action,
            rule.Outbound,
            rule.RuleIds,
            rule.Clients,
            rule.Inbounds,
            rule.Ports,
            rule.SourcePorts,
            rule.Protocol,
            State(leg),
            rule.CreatedUtc,
            rule.UpdatedUtc)
        {
            IsDefault = rule.IsDefault,
            IsBundled = rule.IsBundled,
            Criteria = rule.Criteria,
            ProxyChoice = rule.ProxyChoice,
        };
    }

    /// <summary>
    /// Returns what a request asks a rule to become, keeping what it stays silent about.
    /// </summary>
    public static RouteRule Draft(RouteRequest request, RouteRule? held = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var patch = request.Criterion is null ? null : held;
        var outbound = (request.Outbound ?? patch?.Outbound ?? string.Empty).Trim();
        return new RouteRule
        {
            Name = (request.Name ?? patch?.Name ?? string.Empty).Trim(),
            IsEnabled = request.IsEnabled ?? held?.IsEnabled ?? false,
            Action = (request.Action ?? patch?.Action ?? RouteAction.Out).Trim(),
            Outbound = outbound,
            ProxyChoice = request.ProxyChoice ?? (held is not null && held.Outbound == outbound ? held.ProxyChoice : null),
            RuleIds = request.RuleIds ?? held?.RuleIds ?? [],
            Clients = request.Clients is null ? held?.Clients ?? [] : Clean(request.Clients),
            Inbounds = request.Inbounds is null ? held?.Inbounds ?? [] : Clean(request.Inbounds),
            Ports = request.Ports is null ? patch?.Ports ?? [] : Clean(request.Ports),
            SourcePorts = request.SourcePorts is null ? held?.SourcePorts ?? [] : Clean(request.SourcePorts),
            Protocol = (request.Protocol ?? patch?.Protocol ?? RouteProtocol.Any).Trim(),
        };
    }

    public static TrafficRule? Criterion(RouteRequest request, RouteRule draft, RouteRule? held = null)
    {
        if (request.Criterion is not { } row)
        {
            return null;
        }

        var previous = held is { Criteria: [var one] } ? one : null;
        if (draft.Protocol == RouteProtocol.BitTorrent)
        {
            return new TrafficRule
            {
                Name = draft.Name,
                Targets = row.Targets is null ? previous?.Targets ?? [] : Clean(row.Targets),
                DnsMode = TrafficDnsMode.Skip,
            };
        }

        var defaultMode = held is null && draft.Action == RouteAction.Block
            && (draft.Protocol != RouteProtocol.Any || draft.Ports.Count > 0 || draft.SourcePorts.Count > 0)
                ? TrafficDnsMode.Skip
                : TrafficDnsMode.Default;
        return new TrafficRule
        {
            Name = draft.Name,
            Targets = row.Targets is null ? previous?.Targets ?? [] : Clean(row.Targets),
            DnsMode = row.DnsMode ?? previous?.DnsMode ?? defaultMode,
            Dns = row.Dns is null ? previous?.Dns ?? [] : Clean(row.Dns),
            DnsMembers = row.DnsMembers ?? previous?.DnsMembers ?? new Dictionary<string, IReadOnlyList<string>>(),
        };
    }

    /// <summary>
    /// Returns why a request that names client addresses is refused, or null when it names none.
    /// </summary>
    public static RouteFault? Dropped(RouteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (Clean(request.Sources).Count > 0)
        {
            return new RouteFault("sources-gone", "a rule takes its clients by name, client addresses are not taken");
        }

        var criterion = request.Criterion;
        return criterion is not null && (criterion.Targets?.Any(one => one is null) == true
            || criterion.Dns?.Any(one => one is null) == true
            || criterion.DnsMembers?.Any(one => one.Value is null || one.Value.Any(value => value is null)) == true)
            ? new RouteFault("bad-criterion", "routing destinations and DNS lists must contain strings")
            : null;
    }

    /// <summary>
    /// Returns what a request asks the basic lists to become, keeping the one it stays silent about.
    /// </summary>
    public static RouteBasic Basic(RouteBasicRequest request, RouteBasic held)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(held);

        return held with
        {
            Direct = request.Direct is null ? held.Direct : Clean(request.Direct),
            Block = request.Block is null ? held.Block : Clean(request.Block),
        };
    }

    /// <summary>
    /// Returns the basic lists with what the host carries for them.
    /// </summary>
    public static RouteBasicResponse Basic(RouteBasic basic, RoutePlan plan)
    {
        ArgumentNullException.ThrowIfNull(basic);
        ArgumentNullException.ThrowIfNull(plan);

        return new RouteBasicResponse(
            basic.Direct,
            basic.Block,
            State(plan.Legs.FirstOrDefault(leg => leg.Rule.Id == RouteBasic.DirectId)),
            State(plan.Legs.FirstOrDefault(leg => leg.Rule.Id == RouteBasic.BlockId)),
            basic.UpdatedUtc);
    }

    private static RouteStateBody State(RouteLeg? leg) => leg is null
        ? new RouteStateBody(false, false, string.Empty, string.Empty, 0, 0, 0)
        : new RouteStateBody(
            leg.IsLive,
            leg.IsHeld,
            leg.Fault?.Code ?? string.Empty,
            leg.Fault?.Message ?? string.Empty,
            leg.Mark,
            leg.Cidrs4.Count + leg.Cidrs6.Count,
            leg.Domains.Count);

    private static IReadOnlyList<string> Clean(IReadOnlyList<string>? values) =>
    [
        .. (values ?? [])
            .SelectMany(value => value.Split(Breaks, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    ];
}
