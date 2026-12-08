using System.Net.Sockets;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Tests;

/// <summary>
/// A host that writes down what it was asked to do instead of doing it.
/// </summary>
public sealed class Ledger : IHostNetwork
{
    /// <summary>
    /// What the host was asked to do, in order.
    /// </summary>
    public List<string> Steps { get; } = [];

    /// <summary>
    /// The interfaces the host carries.
    /// </summary>
    public HashSet<string> Links { get; } = [];

    /// <summary>
    /// The interfaces the host carries down.
    /// </summary>
    public HashSet<string> Down { get; } = [];

    /// <summary>
    /// The interface the host reaches the internet through.
    /// </summary>
    public string Uplink { get; set; } = "eth0";

    /// <summary>
    /// The ruleset the host last took.
    /// </summary>
    public string Ruleset { get; private set; } = string.Empty;

    /// <summary>
    /// The ruleset the host last read without putting it on.
    /// </summary>
    public string Checked { get; private set; } = string.Empty;

    /// <summary>
    /// The firewall tables the host holds, in the JSON of nft, by name.
    /// </summary>
    public Dictionary<string, string> Tables { get; } = [];

    /// <summary>
    /// The marks the host holds a rule for.
    /// </summary>
    public HashSet<uint> Rules { get; } = [];

    /// <summary>
    /// Whether the host holds the rule that refuses a marked packet no outbound takes.
    /// </summary>
    public bool Sealed { get; set; }

    /// <summary>
    /// What the host refuses, by the first word of the step.
    /// </summary>
    public string Refuses { get; set; } = string.Empty;

    public string RefusedFirewallTable { get; set; } = string.Empty;

    public int AppliedRouteTables { get; private set; }

    /// <summary>
    /// What the host says when it refuses, empty for its plain refusal.
    /// </summary>
    public string Complaint { get; set; } = string.Empty;

    /// <summary>
    /// Tells whether the host carries an interface.
    /// </summary>
    public Action? BeforeLinkCheck { get; set; }

    public bool HasLink(string name)
    {
        BeforeLinkCheck?.Invoke();
        return Links.Contains(name);
    }

    /// <summary>
    /// Tells whether an interface is on the host and up.
    /// </summary>
    public bool IsUp(string name) => Links.Contains(name) && !Down.Contains(name);

    /// <summary>
    /// Adds an AmneziaWG interface.
    /// </summary>
    public Task AddLinkAsync(string name, CancellationToken ct)
    {
        Links.Add(name);

        return Step($"add {name}");
    }

    /// <summary>
    /// Takes an interface off the host.
    /// </summary>
    public Task RemoveLinkAsync(string name, CancellationToken ct)
    {
        Links.Remove(name);

        return Step($"remove {name}");
    }

    /// <summary>
    /// Sets the MTU and addresses and brings the interface up.
    /// </summary>
    public async Task<int> UpAsync(string name, IReadOnlyList<string> addresses, int mtu, CancellationToken ct)
    {
        await Step($"address {name} {string.Join(" ", addresses)}").ConfigureAwait(false);
        Down.Remove(name);
        await Step($"up {name} {mtu}").ConfigureAwait(false);
        return mtu;
    }

    /// <summary>
    /// Puts the way out through an interface into a routing table.
    /// </summary>
    public bool RouteChanged { get; set; }

    public async Task<bool> RouteAsync(string name, int table, CancellationToken ct)
    {
        await Step($"route {name} {table}");
        return RouteChanged;
    }

    public async Task<bool> DefaultRouteAsync(string name, int table, AddressFamily family, string gateway, CancellationToken ct)
    {
        await Step($"default-route {name} {table} {family} {gateway}");
        return false;
    }

    public async Task<bool> UnreachableRouteAsync(int table, AddressFamily family, CancellationToken ct)
    {
        await Step($"unreachable-route {table} {family}");
        return false;
    }
    public Task<bool> RouteAsync(string name, int table, int mtu, CancellationToken ct) => RouteAsync(name, table, ct);

    /// <summary>
    /// Lets the host pass packets between interfaces, in both families.
    /// </summary>
    public Task ForwardingAsync(CancellationToken ct) => Step("forwarding");

    /// <summary>
    /// Clears a routing table.
    /// </summary>
    public Task ClearRouteAsync(int table, CancellationToken ct) => Step($"clear {table}");

    /// <summary>
    /// Adds or removes the rule that sends a marked packet into a routing table, telling whether it had to.
    /// </summary>
    public async Task<bool> RuleAsync(uint mark, int table, int priority, bool present, CancellationToken ct)
    {
        await Step($"rule {mark} {table} {priority} {present}").ConfigureAwait(false);

        return present ? Rules.Add(mark) : Rules.Remove(mark);
    }

    /// <summary>
    /// Adds the rule that refuses a marked packet no outbound takes, telling whether it had to.
    /// </summary>
    public async Task<bool> SealAsync(CancellationToken ct)
    {
        await Step("seal").ConfigureAwait(false);
        var laid = !Sealed;
        Sealed = true;

        return laid;
    }

    /// <summary>
    /// Returns the interface the host reaches the internet through.
    /// </summary>
    public Task<string> UplinkAsync(CancellationToken ct) => Task.FromResult(Uplink);

    /// <summary>
    /// Puts a firewall ruleset on the host, replacing the one it holds.
    /// </summary>
    public async Task FirewallAsync(string ruleset, CancellationToken ct)
    {
        Ruleset = ruleset;
        await Step("firewall").ConfigureAwait(false);
        if (RefusedFirewallTable.Length > 0
            && ruleset.StartsWith($"table inet {RefusedFirewallTable}\n", StringComparison.Ordinal))
        {
            throw new HostNetworkException($"the host refused '{RefusedFirewallTable}'");
        }

        if (ruleset.StartsWith($"table inet {RouteRuleset.TableName}\n", StringComparison.Ordinal))
        {
            AppliedRouteTables++;
        }
    }

    /// <summary>
    /// Reads a firewall ruleset without putting it on the host.
    /// </summary>
    public Task CheckFirewallAsync(string ruleset, CancellationToken ct)
    {
        Checked = ruleset;

        return Step("check");
    }

    /// <summary>
    /// Returns an inet table of the firewall in the JSON of nft, empty when the host holds no such table.
    /// </summary>
    public async Task<string> ReadFirewallAsync(string table, CancellationToken ct)
    {
        await Step($"read {table}").ConfigureAwait(false);

        return Tables.GetValueOrDefault(table, string.Empty);
    }

    /// <summary>
    /// What the counters of the firewall have seen, by name.
    /// </summary>
    public Dictionary<string, long> Counters { get; } = [];

    /// <summary>
    /// Has a routing table deliver what it is asked about to the host itself, in both families.
    /// </summary>
    public Task LocalRouteAsync(int table, CancellationToken ct) => Step($"local {table}");

    /// <summary>
    /// Returns how many packets a counter of an inet table of the firewall has seen, or null when the host holds no
    /// such counter.
    /// </summary>
    public Task<long?> CounterAsync(string table, string name, CancellationToken ct) =>
        Task.FromResult(Counters.TryGetValue(name, out var seen) ? seen : (long?)null);

    /// <summary>
    /// Tells whether the host was asked to do a step.
    /// </summary>
    public bool Did(string step) => Steps.Any(one => one.StartsWith(step, StringComparison.Ordinal));

    private Task Step(string step)
    {
        Steps.Add(step);

        return Refuses.Length > 0 && step.StartsWith(Refuses, StringComparison.Ordinal)
            ? throw new HostNetworkException(
                Complaint.Length > 0 ? $"'{step}' was refused: {Complaint}" : $"the host refused '{step}'")
            : Task.CompletedTask;
    }
}

/// <summary>
/// Interfaces held in memory instead of by the kernel.
/// </summary>
public sealed class Kernel : IAwgDevices
{
    private readonly Dictionary<string, AwgDevice> _devices = [];

    /// <summary>
    /// The changes the kernel was given, in order.
    /// </summary>
    public List<AwgUpdate> Updates { get; } = [];

    /// <summary>
    /// The interfaces the kernel was asked to read, in order.
    /// </summary>
    public List<string> Asked { get; } = [];

    /// <summary>
    /// Puts an interface in place as though the kernel carried it.
    /// </summary>
    public void Hold(AwgDevice device) => _devices[device.Name] = device;

    /// <summary>
    /// Returns the names of the interfaces the host carries.
    /// </summary>
    public IReadOnlyList<string> Names() => [.. _devices.Keys];

    /// <summary>
    /// Reads one interface, returning null when the host does not carry it.
    /// </summary>
    public AwgDevice? Find(string name)
    {
        Asked.Add(name);

        return _devices.GetValueOrDefault(name);
    }

    /// <summary>
    /// Reads every interface the host carries.
    /// </summary>
    public IReadOnlyList<AwgDevice> List() => [.. _devices.Values];

    /// <summary>
    /// Puts a change on an interface.
    /// </summary>
    public void Apply(AwgUpdate update) => Updates.Add(update);
}

/// <summary>
/// Host tools that answer from a script and write down what they were called with.
/// </summary>
public sealed class Tools : IHostCommands
{
    /// <summary>
    /// The calls the tools took, as command lines.
    /// </summary>
    public List<string> Calls { get; } = [];

    /// <summary>
    /// What the standard input of the last call carried.
    /// </summary>
    public string Input { get; private set; } = string.Empty;

    /// <summary>
    /// What a call whose line starts with the key answers with.
    /// </summary>
    public Dictionary<string, CommandResult> Answers { get; } = [];

    /// <summary>
    /// Runs a tool with the arguments and the standard input it takes.
    /// </summary>
    public Task<CommandResult> RunAsync(
        string file,
        IReadOnlyList<string> arguments,
        string? input,
        CancellationToken ct)
    {
        var line = $"{file} {string.Join(" ", arguments)}".Trim();
        Calls.Add(line);
        Input = input ?? string.Empty;

        foreach (var answer in Answers)
        {
            if (line.StartsWith(answer.Key, StringComparison.Ordinal))
            {
                return Task.FromResult(answer.Value);
            }
        }

        return Task.FromResult(new CommandResult(0, string.Empty, string.Empty));
    }

    /// <summary>
    /// Tells whether a tool was called with a line.
    /// </summary>
    public bool Called(string line) => Calls.Any(one => one.StartsWith(line, StringComparison.Ordinal));
}
