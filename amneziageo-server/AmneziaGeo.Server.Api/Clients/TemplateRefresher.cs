using AmneziaGeo.Server.Api.Rules;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Geo.Files;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Route;
using AmneziaGeo.Server.Routing.Template;

namespace AmneziaGeo.Server.Api.Clients;

/// <summary>
/// What a pass over the entries of a template left.
/// </summary>
/// <param name="Template">The template with the ranges worked out, or as it was when the name servers kept silent.</param>
/// <param name="Silence">The reason for a complete failure.</param>
/// <param name="DnsFailures">The number of unanswered queries.</param>
/// <param name="DnsQueries">The number of distinct queries.</param>
public sealed record TemplateRenewal(ClientTemplate Template, string? Silence, int DnsFailures, int DnsQueries);

/// <summary>
/// Fills the ranges of a client template from its entries.
/// </summary>
public sealed class TemplateRefresher
{
    private const string NoAnswer = "no name server returned a usable DNS response";

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);

    private readonly GeoStore _geo;

    private readonly IGeoFileStore _files;

    private readonly RouteApplier _routing;

    private readonly TimeProvider _time;

    /// <summary>
    /// ctor
    /// </summary>
    public TemplateRefresher(
        GeoStore geo,
        IGeoFileStore files,
        RouteApplier routing,
        TimeProvider time)
    {
        _geo = geo;
        _files = files;
        _routing = routing;
        _time = time;
    }

    /// <summary>
    /// Returns the template with the ranges its entries stand for now.
    /// </summary>
    public async Task<ClientTemplate> ResolveAsync(ClientTemplate template, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(template);

        var (found, _) = await AskAsync(template, ct).ConfigureAwait(false);

        return Taken(template, found);
    }

    /// <summary>
    /// Returns the template with the ranges its entries stand for now, or as it was when the name servers kept silent.
    /// </summary>
    public async Task<TemplateRenewal> RenewAsync(ClientTemplate template, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(template);

        var (found, silence) = await AskAsync(template, ct).ConfigureAwait(false);

        return new TemplateRenewal(silence is null ? Taken(template, found) : template, silence, found.DnsFailures, found.DnsQueries);
    }

    /// <summary>
    /// Returns what the entries stand for now, the names left to the stand-in addresses when they take them.
    /// </summary>
    public async Task<TemplateResolution> FindAsync(
        IReadOnlyList<string> entries, bool standIns, CancellationToken ct, TemplateRoutingDns? dns = null) =>
        (await AskAsync(new ClientTemplate { Name = string.Empty, Entries = entries, StandIns = standIns, RoutingDns = dns },
            ct, preview: true).ConfigureAwait(false)).Found;

    // Works the entries out and tells why the name servers left the names unanswered.
    private async Task<(TemplateResolution Found, string? Silence)> AskAsync(
        ClientTemplate template, CancellationToken ct, bool preview = false)
    {
        var entries = template.Entries;
        ArgumentNullException.ThrowIfNull(entries);

        if (entries.Count == 0)
        {
            return (new TemplateResolution([], [], []), null);
        }

        var sources = await _geo.ListAsync(ct).ConfigureAwait(false);
        var plan = await _routing.ReadAsync(ct).ConfigureAwait(false);
        using var routes = new DnsRoutes(() => plan, wait: Wait);
        var sourcesByDns = new Dictionary<string, IDnsUpstream>(StringComparer.Ordinal);
        var policies = TemplateDnsRules.Keep(template.RoutingDns, entries);
        var resolver = new TemplateResolver(routes, ForEntry);
        var found = await resolver.ResolveAsync(entries, GeoIndex.Load(sources, _files), template.StandIns, ct,
            preview ? null : template with { RoutingDns = policies }).ConfigureAwait(false);

        return (found, found.DnsUnavailable ? routes.Fault ?? NoAnswer : null);

        IDnsUpstream ForEntry(string entry)
        {
            var choice = TemplateDnsRules.Choice(policies, entry);
            if (choice is null || choice.Mode == TemplateDnsRules.Routing)
            {
                return routes;
            }

            var selected = Select(plan, choice);
            var key = selected.Way.Fault?.Message ?? selected.Key + string.Join("\n", selected.Alternates.Select(one => one.Key));
            if (!sourcesByDns.TryGetValue(key, out var upstream))
            {
                upstream = routes.ForResolution(selected);
                sourcesByDns[key] = upstream;
            }

            return upstream;
        }
    }

    private static DnsResolution Select(RoutePlan plan, TemplateDnsChoice choice) => choice.Mode switch
    {
        TemplateDnsRules.System => DnsRouting.ForSystem(plan),
        TemplateDnsRules.Linked => DnsRouting.ForLinked(plan, choice.OutboundId),
        TemplateDnsRules.Google => DnsRouting.ForServers(["8.8.8.8", "8.8.4.4"]),
        TemplateDnsRules.Cloudflare => DnsRouting.ForServers(["1.1.1.1", "1.0.0.1"]),
        _ => DnsRouting.ForServers(TemplateDnsRules.Servers(choice)),
    };

    private ClientTemplate Taken(ClientTemplate template, TemplateResolution found) => template with
    {
        AllowedIps = found.AllowedIps,
        Missed = found.Missed,
        DnsSnapshot = found.Snapshot,
        RefreshedUtc = template.Entries.Count == 0 ? null
            : found.DnsUnavailable ? template.RefreshedUtc
            : _time.GetUtcNow(),
    };
}
