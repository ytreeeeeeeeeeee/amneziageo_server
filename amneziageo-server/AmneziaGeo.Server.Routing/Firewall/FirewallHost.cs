using System.ComponentModel;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Routing.Host;

namespace AmneziaGeo.Server.Routing.Firewall;

/// <summary>
/// What holding the ports open left.
/// </summary>
/// <param name="Engine">What the panel held the ports open with.</param>
/// <param name="IsDone">Whether the host took the plan.</param>
/// <param name="Message">What the host answered when it refused.</param>
public sealed record FirewallSync(string Engine, bool IsDone, string Message)
{
    /// <summary>
    /// Returns the answer of a host that took the plan.
    /// </summary>
    public static FirewallSync Done(string engine) => new(engine, true, string.Empty);
}

/// <summary>
/// Whether the panel may change the firewall of the host, and what keeps it from doing so.
/// </summary>
/// <param name="Engine">What the panel holds the ports open with.</param>
/// <param name="IsAble">Whether the panel may change the firewall.</param>
/// <param name="Reason">What keeps the panel from it: no-rights or host-ufw, empty when nothing does.</param>
/// <param name="Message">What the host answered when it refused.</param>
public sealed record FirewallReach(string Engine, bool IsAble, string Reason, string Message)
{
    /// <summary>
    /// The host does not let the panel change its firewall.
    /// </summary>
    public const string NoRights = "no-rights";

    /// <summary>
    /// The host runs a ufw the panel does not reach, and what that ufw drops the table of the panel does not let in.
    /// </summary>
    public const string HostUfw = "host-ufw";

    /// <summary>
    /// Returns the answer of a host whose firewall the panel may change.
    /// </summary>
    public static FirewallReach Able(string engine) => new(engine, true, string.Empty, string.Empty);
}

/// <summary>
/// An interface the clients come in on, with the addresses it carries.
/// </summary>
/// <param name="Name">The name of the interface.</param>
/// <param name="Addresses">The addresses of the interface, each with its prefix length.</param>
public sealed record Doorway(string Name, IReadOnlyList<string> Addresses);

/// <summary>
/// Holds the ports of the panel open in the firewall of the host.
/// </summary>
public sealed class FirewallHost
{
    /// <summary>
    /// What the ports are opened with where the host has ufw.
    /// </summary>
    public const string Ufw = "ufw";

    /// <summary>
    /// What the ports are opened with where the host has no ufw.
    /// </summary>
    public const string Table = "nft";

    private const string Nft = "nft";

    private const string UserInput = "ufw-user-input";

    private const string Udp = "udp";

    private const string NotLocal = "ufw-not-local";

    private const string Unreached =
        "the host runs ufw, which the panel does not reach from here, and what ufw drops the table of the panel does not let in";

    private static readonly string[] Places = ["/usr/sbin/ufw", "/sbin/ufw", "/usr/bin/ufw", "/bin/ufw"];

    private readonly IHostCommands _commands;

    private readonly IHostNetwork _network;

    private readonly string _tool;

    /// <summary>
    /// ctor
    /// </summary>
    public FirewallHost(IHostCommands commands, IHostNetwork network, string? tool = null)
    {
        _commands = commands;
        _network = network;
        _tool = tool ?? Array.Find(Places, File.Exists) ?? string.Empty;
    }

    /// <summary>
    /// Tells what the panel holds the ports open with.
    /// </summary>
    public string Engine => _tool.Length > 0 ? Ufw : Table;

    /// <summary>
    /// Opens what the plan names and closes what the panel opened before it.
    /// </summary>
    public async Task<FirewallSync> ApplyAsync(FirewallPlan plan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);

        try
        {
            return _tool.Length > 0
                ? await UfwAsync(plan, ct).ConfigureAwait(false)
                : await TableAsync(plan, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
            when (ex is HostNetworkException or IOException or UnauthorizedAccessException
                or InvalidOperationException)
        {
            return new FirewallSync(Engine, false, ex.Message);
        }
    }

    /// <summary>
    /// Hands ports the panel holds open no longer over to the host, right before the plan that drops them is applied:
    /// ufw takes the rule of the panel for each one again under a comment without its mark, so the port stays open as
    /// a rule of the host that the panel never takes out. The table of the open ports keeps nothing.
    /// </summary>
    public async Task<FirewallSync> KeepAsync(IReadOnlyList<FirewallPort> ports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ports);

        if (_tool.Length == 0 || ports.Count == 0)
        {
            return FirewallSync.Done(Engine);
        }

        try
        {
            var shown = await RunAsync(["show", "added"], ct).ConfigureAwait(false);
            if (!shown.IsOk)
            {
                return new FirewallSync(Ufw, false, shown.Complaint);
            }

            foreach (var rule in UfwRules.Kept(ports, UfwRules.Read(shown.Output)))
            {
                var kept = await RunAsync(UfwRules.Add(rule), ct).ConfigureAwait(false);
                if (!kept.IsOk)
                {
                    return new FirewallSync(Ufw, false, kept.Complaint);
                }
            }

            return FirewallSync.Done(Ufw);
        }
        catch (Exception ex)
            when (ex is HostNetworkException or IOException or UnauthorizedAccessException
                or InvalidOperationException)
        {
            return new FirewallSync(Ufw, false, ex.Message);
        }
    }

    /// <summary>
    /// Tells whether the panel may change the firewall of the host: ufw shows the rules it was given only to a caller
    /// that may change them; where the host has no ufw of its own here, the chains of a ufw outside the reach of the
    /// panel are looked for, and the table of the open ports has to pass a dry run.
    /// </summary>
    public async Task<FirewallReach> ReachAsync(CancellationToken ct)
    {
        try
        {
            if (_tool.Length > 0)
            {
                var shown = await RunAsync(["show", "added"], ct).ConfigureAwait(false);

                return shown.IsOk
                    ? FirewallReach.Able(Ufw)
                    : new FirewallReach(Ufw, false, FirewallReach.NoRights, shown.Complaint);
            }

            var chain = await _commands.RunAsync(Nft, ["list", "chain", "ip", "filter", UserInput], null, ct)
                .ConfigureAwait(false);
            if (chain.IsOk)
            {
                return new FirewallReach(Table, false, FirewallReach.HostUfw, Unreached);
            }

            await _network.CheckFirewallAsync(OpenRuleset.Text(FirewallPlan.None), ct).ConfigureAwait(false);

            return FirewallReach.Able(Table);
        }
        catch (Exception ex)
            when (ex is HostNetworkException or IOException or UnauthorizedAccessException
                or InvalidOperationException or Win32Exception)
        {
            return new FirewallReach(Engine, false, FirewallReach.NoRights, ex.Message);
        }
    }

    /// <summary>
    /// Tells whether the host drops what comes in for an address that is not its own, as ufw does.
    /// </summary>
    public async Task<bool> DropsForeignAsync(CancellationToken ct)
    {
        try
        {
            var chain = await _commands.RunAsync(Nft, ["list", "chain", "ip", "filter", NotLocal], null, ct)
                .ConfigureAwait(false);

            return chain.IsOk && chain.Output.Contains("drop", StringComparison.Ordinal);
        }
        catch (Exception ex)
            when (ex is HostNetworkException or IOException or UnauthorizedAccessException
                or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Tells whether the firewall of the host lets a port in from outside: open, closed or unknown.
    /// </summary>
    public async Task<string> StateAsync(string protocol, int port, CancellationToken ct) =>
        (await StatesAsync([new FirewallPort(protocol, port, string.Empty)], ct).ConfigureAwait(false))[0];

    /// <summary>
    /// Tells for each port whether the firewall of the host lets it in from outside, reading the firewall once.
    /// </summary>
    public async Task<IReadOnlyList<string>> StatesAsync(IReadOnlyList<FirewallPort> ports, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ports);

        if (ports.Count == 0)
        {
            return [];
        }

        if (_tool.Length > 0)
        {
            var status = await RunAsync(["status", "verbose"], ct).ConfigureAwait(false);

            return [.. ports.Select(one => status.IsOk ? PortState.OfUfw(status.Output, one.Protocol, one.Port) : PortState.Unknown)];
        }

        var input = await _commands.RunAsync(Nft, ["list", "chain", "ip", "filter", "INPUT"], null, ct).ConfigureAwait(false);
        var rules = await _commands.RunAsync(Nft, ["list", "chain", "ip", "filter", UserInput], null, ct)
            .ConfigureAwait(false);

        return
        [
            .. ports.Select(one => input.IsOk && rules.IsOk
                ? PortState.OfChains(input.Output, rules.Output, one.Protocol, one.Port)
                : PortState.Unknown),
        ];
    }

    /// <summary>
    /// Returns the interfaces whose clients the firewall of the host keeps from a UDP port of the host, over IPv4 or
    /// over IPv6 where the interface carries IPv6; a rule from the subnets of an interface lets its clients in, and a
    /// host without ufw keeps nobody out.
    /// </summary>
    public async Task<IReadOnlyList<string>> KeptOutAsync(IReadOnlyList<Doorway> doorways, int port, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(doorways);

        if (doorways.Count == 0)
        {
            return [];
        }

        try
        {
            if (_tool.Length > 0)
            {
                var status = await RunAsync(["status", "verbose"], ct).ConfigureAwait(false);

                return status.IsOk
                    ? [.. doorways.Where(door => PortState.OfUfw(status.Output, Udp, port, door.Name, door.Addresses) == PortState.Closed).Select(door => door.Name)]
                    : [];
            }

            if (await ChainsAsync("ip", "ufw", ct).ConfigureAwait(false) is not { } four)
            {
                return [];
            }

            var six = await ChainsAsync("ip6", "ufw6", ct).ConfigureAwait(false);

            return
            [
                .. doorways
                    .Where(door => KeepsOut(four, six, port, door))
                    .Select(door => door.Name),
            ];
        }
        catch (Exception ex)
            when (ex is HostNetworkException or IOException or UnauthorizedAccessException
                or InvalidOperationException or Win32Exception)
        {
            return [];
        }
    }

    // Tells whether the chains of ufw keep the clients of an interface from a UDP port in a family the interface carries.
    private static bool KeepsOut((string Input, string Rules) four, (string Input, string Rules)? six, int port, Doorway door)
    {
        var carriesSix = Carries(door, six: true);
        if ((Carries(door, six: false) || !carriesSix)
            && PortState.OfChains(four.Input, four.Rules, Udp, port, door.Name, door.Addresses) == PortState.Closed)
        {
            return true;
        }

        return carriesSix && six is { } other
            && PortState.OfChains(other.Input, other.Rules, Udp, port, door.Name, door.Addresses) == PortState.Closed;
    }

    // Tells whether an interface carries an address of a family.
    private static bool Carries(Doorway door, bool six) =>
        door.Addresses.Any(text => AwgAllowedIp.TryParse(text, out var range) && range.IsSix == six);

    // Returns the input chain of one family and the rules ufw reads in it ahead of its policy, or null without ufw.
    private async Task<(string Input, string Rules)?> ChainsAsync(string family, string prefix, CancellationToken ct)
    {
        var input = await _commands.RunAsync(Nft, ["list", "chain", family, "filter", "INPUT"], null, ct).ConfigureAwait(false);
        var before = await _commands.RunAsync(Nft, ["list", "chain", family, "filter", prefix + "-before-input"], null, ct)
            .ConfigureAwait(false);
        var rules = await _commands.RunAsync(Nft, ["list", "chain", family, "filter", prefix + "-user-input"], null, ct)
            .ConfigureAwait(false);
        if (!input.IsOk || !rules.IsOk)
        {
            return null;
        }

        return (input.Output, (before.IsOk ? before.Output + "\n" : string.Empty) + rules.Output);
    }

    internal async Task<FirewallSync> AllowTunnelAsync(long id, TunnelFirewallCheck[] checks, CancellationToken ct)
    {
        var rules = checks.Select(check => TunnelAccess.Rule(id, check)).OfType<FirewallRule>().ToArray();
        if (Engine != Ufw || rules.Length != checks.Length || rules.Length == 0)
        {
            return new FirewallSync(Engine, false, "no applicable UFW rule");
        }

        var status = await RunAsync(["status"], ct).ConfigureAwait(false);
        if (!status.IsOk || !status.Output.StartsWith("Status: active", StringComparison.Ordinal))
        {
            return new FirewallSync(Engine, false, "UFW is not active in the panel environment");
        }

        var closed = checks[0].State == PortState.Closed;
        var existing = await RunAsync(["show", "added"], ct).ConfigureAwait(false);
        if (!existing.IsOk)
        {
            return new FirewallSync(Engine, false, existing.Complaint);
        }

        var held = UfwRules.Others(existing.Output).Concat(UfwRules.Read(existing.Output)).ToArray();
        foreach (var rule in rules)
        {
            var args = UfwRules.Add(rule).ToList();
            var index = rule.IsRoute ? 1 : 0;
            var exactBlock = held.Any(other => other.Arguments.Count == rule.Arguments.Count
                && other.Arguments[index] is "deny" or "reject"
                && other.Arguments.Take(index).SequenceEqual(args.Take(index))
                && other.Arguments.Skip(index + 1).SequenceEqual(rule.Arguments.Skip(index + 1)));
            if (exactBlock && !closed)
            {
                return new FirewallSync(Engine, false, "a matching deny rule was not confirmed");
            }

            if (closed && !exactBlock)
            {
                args.Insert(index, "prepend");
            }

            var result = await RunAsync(args, ct).ConfigureAwait(false);
            if (!result.IsOk)
            {
                return new FirewallSync(Engine, false, result.Complaint);
            }
        }

        return FirewallSync.Done(Engine);
    }

    private async Task<FirewallSync> UfwAsync(FirewallPlan plan, CancellationToken ct)
    {
        var shown = await RunAsync(["show", "added"], ct).ConfigureAwait(false);
        if (!shown.IsOk)
        {
            return new FirewallSync(Ufw, false, shown.Complaint);
        }

        var held = UfwRules.Read(shown.Output);
        var (put, take) = UfwRules.Difference(
            [.. UfwRules.Wanted(plan), .. held.Where(rule => plan.TunnelScopes.Any(scope => scope.Keeps(rule)))],
            held,
            UfwRules.Others(shown.Output));
        foreach (var rule in put)
        {
            var added = await RunAsync(UfwRules.Add(rule), ct).ConfigureAwait(false);
            if (!added.IsOk)
            {
                return new FirewallSync(Ufw, false, added.Complaint);
            }
        }

        foreach (var rule in take)
        {
            var dropped = await RunAsync(UfwRules.Drop(rule), ct).ConfigureAwait(false);
            if (!dropped.IsOk)
            {
                return new FirewallSync(Ufw, false, dropped.Complaint);
            }
        }

        return FirewallSync.Done(Ufw);
    }

    private async Task<FirewallSync> TableAsync(FirewallPlan plan, CancellationToken ct)
    {
        await _network.FirewallAsync(OpenRuleset.Text(plan), ct).ConfigureAwait(false);

        return FirewallSync.Done(Table);
    }

    private async Task<CommandResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct) =>
        await _commands.RunAsync(_tool, arguments, null, ct).ConfigureAwait(false);
}
