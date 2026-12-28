using System.ComponentModel;
using System.Net;
using System.Text.Json;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Route;
using Microsoft.Extensions.Logging;

namespace AmneziaGeo.Server.Routing.Firewall;

public sealed record TunnelFirewallCheck(string Kind, string Interface, string Source, string Destination, int Port,
    string Protocol, string State);

public sealed record TunnelFirewallStatus(bool ResolverRunning, IReadOnlyList<TunnelFirewallCheck> Checks);

internal sealed record TunnelFirewallFamily(string Filter, string Outbound)
{
    internal static string DirectDevice(string routes)
    {
        try
        {
            using var json = JsonDocument.Parse(routes);
            if (json.RootElement.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            var devices = json.RootElement.EnumerateArray()
                .Select(Device)
                .Where(device => device.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            return devices is [var outbound] ? outbound : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static string Device(JsonElement route) => route.ValueKind == JsonValueKind.Object
        && route.TryGetProperty("dev", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}

public sealed class TunnelFirewall(IHostCommands commands, ILogger<TunnelFirewall> logger)
{
    public const string MissingUserAllow = "no-user-allow";

    private readonly Lock _reading = new();
    private Task<string?>? _four;
    private Task<string?>? _six;

    public static bool NeedsAttention(string state) => state is PortState.Closed or MissingUserAllow;

    /// <summary>
    /// Checks TCP access from one VPN peer to the update listener.
    /// </summary>
    public async Task<string> InputAsync(
        string inbound,
        AwgAllowedIp source,
        IPAddress target,
        int port,
        CancellationToken ct)
    {
        var filter = await FilterAsync(source.IsSix, ct).ConfigureAwait(false);
        return Input(filter, inbound, source, target, port);
    }

    private static string Input(
        string? filter,
        string inbound,
        AwgAllowedIp source,
        IPAddress target,
        int port)
    {
        if (filter is null)
        {
            return PortState.Unknown;
        }

        var traffic = new TunnelTraffic(inbound, source, "", target, port, FirewallPlan.Tcp);
        return UfwTraffic.State(filter, traffic);
    }

    public async Task<TunnelFirewallStatus> ReadAsync(
        IReadOnlyList<ServerConfig> configs,
        DnsState resolver,
        CancellationToken ct,
        RoutePlan? plan = null,
        int updatePort = 0)
    {
        if (!configs.Any(config => config.IsEnabled && config.Address.Count > 0) || !OperatingSystem.IsLinux())
        {
            return new TunnelFirewallStatus(resolver.IsRunning, []);
        }

        var four = ReadFamilyAsync(false, ct);
        var six = ReadFamilyAsync(true, ct);
        await Task.WhenAll(four, six).ConfigureAwait(false);
        var fourFamily = await four.ConfigureAwait(false);
        var sixFamily = await six.ConfigureAwait(false);

        var checks = new List<TunnelFirewallCheck>();
        foreach (var config in configs.Where(config => config.IsEnabled))
        {
            var direct = Direct(plan, config.Name);
            var results = Check(config, resolver, fourFamily, sixFamily, direct, updatePort);
            checks.AddRange(results);
        }

        return new TunnelFirewallStatus(resolver.IsRunning, checks);
    }

    public async Task<FirewallSync> AllowAsync(ServerConfig config, DnsState resolver, RoutePlan? plan,
        FirewallHost host, TunnelFirewallCheck[] requested, CancellationToken ct)
    {
        var before = await ReadAsync([config], resolver, ct, plan).ConfigureAwait(false);
        if (!config.IsEnabled || requested.Length is < 1 or > 2 || requested.Any(item => item is null))
        {
            return new FirewallSync(host.Engine, false, "invalid tunnel access request");
        }

        var first = requested[0];
        var selected = before.Checks.Where(check => SamePath(check, first) && check.State == first.State).Distinct().ToArray();
        if (!NeedsAttention(first.State) || selected.Length != requested.Length || selected.Except(requested).Any())
        {
            return new FirewallSync(host.Engine, false, "the reported firewall rules have changed");
        }

        try
        {
            var result = await host.AllowTunnelAsync(config.Id, selected, ct).ConfigureAwait(false);
            if (!result.IsDone)
            {
                return result;
            }

            var after = await ReadAsync([config], resolver, ct, plan).ConfigureAwait(false);
            return selected.All(check => after.Checks.Contains(check with { State = PortState.Open }))
                ? result
                : new FirewallSync(host.Engine, false, "the requested traffic is not confirmed open after applying UFW rules");
        }
        catch (Exception ex) when (ex is HostNetworkException or IOException or UnauthorizedAccessException
            or InvalidOperationException or Win32Exception)
        {
            logger.LogWarning(ex, "UFW could not allow traffic on {Interface}", config.Name);
            return new FirewallSync(host.Engine, false, ex.Message);
        }
    }

    private static bool SamePath(TunnelFirewallCheck a, TunnelFirewallCheck b) =>
        a.Kind == b.Kind && a.Interface == b.Interface && a.Source == b.Source
        && a.Destination == b.Destination && a.Port == b.Port;

    private static bool Direct(RoutePlan? plan, string name) =>
        plan is null || plan.Legs.Any(leg => leg.IsLive && leg.IsDirect
            && (leg.Rule.Inbounds.Count == 0 || leg.Rule.Inbounds.Contains(name, StringComparer.Ordinal)));

    // Shares concurrent reads without retaining completed firewall snapshots.
    private Task<string?> FilterAsync(bool six, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_reading)
        {
            ref var running = ref (six ? ref _six : ref _four);
            if (running is null || running.IsCompleted)
            {
                running = ReadFilterAsync(six);
            }

            return running.WaitAsync(ct);
        }
    }

    private async Task<string?> ReadFilterAsync(bool six)
    {
        try
        {
            var file = six ? "ip6tables-save" : "iptables-save";
            var arguments = new[] { "-t", "filter" };
            var filter = await commands.RunAsync(file, arguments, null, CancellationToken.None).ConfigureAwait(false);
            return filter.IsOk && UfwTraffic.Active(filter.Output) ? filter.Output : null;
        }
        catch (Exception ex) when (ex is HostNetworkException or IOException or UnauthorizedAccessException
            or InvalidOperationException or Win32Exception)
        {
            var family = six ? 6 : 4;
            logger.LogDebug(ex, "The UFW rules for IPv{Family} could not be read", family);
            return null;
        }
    }

    private async Task<TunnelFirewallFamily?> ReadFamilyAsync(bool six, CancellationToken ct)
    {
        var filter = await FilterAsync(six, ct).ConfigureAwait(false);
        if (filter is null)
        {
            return null;
        }

        try
        {
            var arguments = new[] { six ? "-6" : "-4", "-j", "route", "show", "default" };
            var routes = await commands.RunAsync("ip", arguments, null, ct).ConfigureAwait(false);
            var outbound = routes.IsOk ? TunnelFirewallFamily.DirectDevice(routes.Output) : string.Empty;
            return new TunnelFirewallFamily(filter, outbound);
        }
        catch (Exception ex) when (ex is HostNetworkException or IOException or UnauthorizedAccessException
            or InvalidOperationException or Win32Exception)
        {
            var family = six ? 6 : 4;
            logger.LogDebug(ex, "The IPv{Family} default route could not be read", family);
            return new TunnelFirewallFamily(filter, string.Empty);
        }
    }

    internal static IEnumerable<TunnelFirewallCheck> Check(
        ServerConfig config,
        DnsState resolver,
        TunnelFirewallFamily? four,
        TunnelFirewallFamily? six,
        bool direct = true,
        int updatePort = 0)
    {
        var addresses = config.Address
            .Select(text => AwgAllowedIp.TryParse(text, out var address) ? address : null)
            .OfType<AwgAllowedIp>()
            .ToArray();
        if (updatePort > 0)
        {
            foreach (var address in addresses.Distinct())
            {
                var filter = address.IsSix ? six?.Filter : four?.Filter;
                var network = address.Network();
                var target = address.Address;
                var state = Input(filter, config.Name, network, target, updatePort);
                var source = network.ToString();
                var destination = target.ToString();
                yield return new TunnelFirewallCheck("updates", config.Name, source, destination, updatePort, FirewallPlan.Tcp, state);
            }
        }

        var listeners = resolver.Listening
            .Select(text => DnsRules.Address(text, out var address) ? address : null)
            .OfType<IPAddress>()
            .ToHashSet();
        foreach (var source in addresses.Select(one => one.Network()).Distinct())
        {
            var family = source.IsSix ? six : four;
            if (family is null)
            {
                continue;
            }

            if (direct && family.Outbound.Length > 0 && family.Outbound != config.Name)
            {
                var traffic = new TunnelTraffic(config.Name, source, family.Outbound);
                yield return new TunnelFirewallCheck("forward", config.Name, source.ToString(), family.Outbound, 0, "",
                    UfwTraffic.State(family.Filter, traffic));
            }

            if (resolver.Settings is not { IsEnabled: true } running || !resolver.IsRunning)
            {
                continue;
            }

            foreach (var target in addresses.Select(one => one.Address)
                .Where(one => one.AddressFamily == source.Address.AddressFamily).Distinct()
                .Where(one => listeners.Contains(one) || listeners.Contains(source.IsSix ? IPAddress.IPv6Any : IPAddress.Any)))
            {
                foreach (var protocol in new[] { FirewallPlan.Udp, FirewallPlan.Tcp })
                {
                    var traffic = new TunnelTraffic(config.Name, source, "", target, running.Port, protocol);
                    yield return new TunnelFirewallCheck("dns", config.Name, source.ToString(), target.ToString(), running.Port,
                        protocol, UfwTraffic.State(family.Filter, traffic));
                }
            }
        }
    }

}
