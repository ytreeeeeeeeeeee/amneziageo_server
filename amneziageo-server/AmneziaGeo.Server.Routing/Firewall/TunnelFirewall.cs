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

    public static bool NeedsAttention(string state) => state is PortState.Closed or MissingUserAllow;
    public async Task<TunnelFirewallStatus> ReadAsync(
        IReadOnlyList<ServerConfig> configs, DnsState resolver, CancellationToken ct, RoutePlan? plan = null)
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

        return new TunnelFirewallStatus(resolver.IsRunning,
            [.. configs.Where(config => config.IsEnabled).SelectMany(config => Check(config, resolver, fourFamily, sixFamily, Direct(plan, config.Name)))]);
    }

    private static bool Direct(RoutePlan? plan, string name) =>
        plan is null || plan.Legs.Any(leg => leg.IsLive && leg.IsDirect
            && (leg.Rule.Inbounds.Count == 0 || leg.Rule.Inbounds.Contains(name, StringComparer.Ordinal)));

    private async Task<TunnelFirewallFamily?> ReadFamilyAsync(bool six, CancellationToken ct)
    {
        try
        {
            var filter = await commands.RunAsync(six ? "ip6tables-save" : "iptables-save", ["-t", "filter"], null, ct)
                .ConfigureAwait(false);
            if (!filter.IsOk || !UfwTraffic.Active(filter.Output))
            {
                return null;
            }

            var routes = await commands.RunAsync("ip", [six ? "-6" : "-4", "-j", "route", "show", "default"], null, ct)
                .ConfigureAwait(false);
            return new TunnelFirewallFamily(filter.Output, routes.IsOk ? TunnelFirewallFamily.DirectDevice(routes.Output) : string.Empty);
        }
        catch (Exception ex) when (ex is HostNetworkException or IOException or UnauthorizedAccessException
            or InvalidOperationException or Win32Exception)
        {
            logger.LogDebug(ex, "The UFW rules for IPv{Family} could not be read", six ? 6 : 4);
            return null;
        }
    }

    internal static IEnumerable<TunnelFirewallCheck> Check(
        ServerConfig config, DnsState resolver, TunnelFirewallFamily? four, TunnelFirewallFamily? six, bool direct = true)
    {
        var addresses = config.Address
            .Select(text => AwgAllowedIp.TryParse(text, out var address) ? address : null)
            .OfType<AwgAllowedIp>()
            .ToArray();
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
