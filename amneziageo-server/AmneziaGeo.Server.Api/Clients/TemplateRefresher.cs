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
/// <param name="Silence">Why the name servers left the names unanswered, or null when they answered.</param>
public sealed record TemplateRenewal(ClientTemplate Template, string? Silence);

/// <summary>
/// Fills the ranges of a client template from its entries.
/// </summary>
public sealed class TemplateRefresher
{
    private const string NoAnswer = "no name server answered";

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

        var (found, _) = await AskAsync(template.Entries, template.StandIns, template.RoutingDns, ct).ConfigureAwait(false);

        return Taken(template, found);
    }

    /// <summary>
    /// Returns the template with the ranges its entries stand for now, or as it was when the name servers kept silent.
    /// </summary>
    public async Task<TemplateRenewal> RenewAsync(ClientTemplate template, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(template);

        var (found, silence) = await AskAsync(template.Entries, template.StandIns, template.RoutingDns, ct).ConfigureAwait(false);

        return silence is null ? new TemplateRenewal(Taken(template, found), null) : new TemplateRenewal(template, silence);
    }

    /// <summary>
    /// Returns what the entries stand for now, the names left to the stand-in addresses when they take them.
    /// </summary>
    public async Task<TemplateResolution> FindAsync(
        IReadOnlyList<string> entries, bool standIns, CancellationToken ct, TemplateRoutingDns? dns = null) =>
        (await AskAsync(entries, standIns, dns, ct).ConfigureAwait(false)).Found;

    // Works the entries out and tells why the name servers left the names unanswered.
    private async Task<(TemplateResolution Found, string? Silence)> AskAsync(
        IReadOnlyList<string> entries,
        bool standIns,
        TemplateRoutingDns? dns,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (entries.Count == 0)
        {
            return (new TemplateResolution([], [], []), null);
        }

        var sources = await _geo.ListAsync(ct).ConfigureAwait(false);
        var plan = await _routing.ReadAsync(ct).ConfigureAwait(false);
        using var routes = new DnsRoutes(() => plan, wait: Wait);
        var tally = new Tally();
        var routing = tally.Wrap(routes);
        var sourcesByDns = new Dictionary<string, IDnsUpstream>(StringComparer.Ordinal);
        var policies = TemplateDnsRules.Keep(dns, entries);
        var resolver = new TemplateResolver(routing, ForEntry);
        var found = await resolver.ResolveAsync(entries, GeoIndex.Load(sources, _files), standIns, ct).ConfigureAwait(false);

        return (found, tally.Silence(routes.Fault, null));

        IDnsUpstream ForEntry(string entry)
        {
            var choice = policies?.Overrides?.GetValueOrDefault(TemplateList.Entry(entry) ?? entry) ?? policies?.Default;
            if (choice is null || choice.Mode == TemplateDnsRules.Routing)
            {
                return routing;
            }

            var selected = Select(plan, choice);
            var key = selected.Way.Fault?.Message ?? selected.Key + string.Join("\n", selected.Alternates.Select(one => one.Key));
            if (!sourcesByDns.TryGetValue(key, out var upstream))
            {
                upstream = tally.Wrap(routes.ForResolution(selected));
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

    private ClientTemplate Taken(ClientTemplate template, TemplateResolution found) =>
        template.Entries.Count == 0
            ? template with { AllowedIps = [], Missed = [], RefreshedUtc = null }
            : template with { AllowedIps = found.AllowedIps, Missed = found.Missed, RefreshedUtc = _time.GetUtcNow() };

    // Counts the questions passed on to the name servers and the ones they answered.
    private sealed class Tally
    {
        private int _asked;

        private int _answered;

        public IDnsUpstream Wrap(IDnsUpstream upstream) => new Counted(this, upstream);

        // Returns why the names went unanswered, or null when the name servers answered them.
        public string? Silence(string? fault, string? way)
        {
            if (Volatile.Read(ref _asked) == 0)
            {
                return null;
            }

            if (fault is not null)
            {
                return fault;
            }

            return Volatile.Read(ref _answered) == 0 ? way ?? NoAnswer : null;
        }

        private sealed class Counted(Tally tally, IDnsUpstream upstream) : IDnsUpstream
        {
            public async Task<byte[]?> AskAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct)
            {
                Interlocked.Increment(ref tally._asked);
                var answer = await upstream.AskAsync(question, stream, ct).ConfigureAwait(false);
                if (answer is not null)
                {
                    Interlocked.Increment(ref tally._answered);
                }

                return answer;
            }
        }
    }
}
