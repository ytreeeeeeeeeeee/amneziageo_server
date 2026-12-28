using System.Net;
using System.Net.Sockets;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Routing.Template;

/// <summary>
/// What one entry of a template came out as.
/// </summary>
/// <param name="Entry">The entry as the template keeps it.</param>
/// <param name="AllowedIps">The ranges the entry stands for.</param>
public sealed record TemplatePart(string Entry, IReadOnlyList<string> AllowedIps);

/// <summary>
/// What the entries of a template came out as.
/// </summary>
/// <param name="AllowedIps">The ranges the client file carries.</param>
/// <param name="Missed">The entries nothing was found for.</param>
/// <param name="Parts">What each entry gave on its own.</param>
public sealed record TemplateResolution(
    IReadOnlyList<string> AllowedIps,
    IReadOnlyList<string> Missed,
    IReadOnlyList<TemplatePart> Parts)
{
    public TemplateDnsSnapshot? Snapshot { get; init; }

    public int DnsQueries { get; init; }

    public int DnsFailures { get; init; }

    public bool DnsUnavailable => DnsQueries > 0 && DnsFailures == DnsQueries;
}

/// <summary>
/// Turns the entries of a template into ranges: geo keys over the databases, names through the name servers.
/// </summary>
public sealed class TemplateResolver
{
    /// <summary>
    /// The most names one pass asks about.
    /// </summary>
    public const int MaxNames = 4000;

    /// <summary>
    /// The longest one pass asks the name servers for.
    /// </summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);

    private const int Concurrency = 16;

    private readonly IDnsUpstream _upstream;

    private readonly Func<string, IDnsUpstream>? _forEntry;

    /// <summary>
    /// ctor
    /// </summary>
    public TemplateResolver(IDnsUpstream upstream, Func<string, IDnsUpstream>? forEntry = null)
    {
        _upstream = upstream;
        _forEntry = forEntry;
    }

    /// <summary>
    /// Returns the ranges the entries stand for, what each of them gave and the ones that gave none.
    /// </summary>
    public Task<TemplateResolution> ResolveAsync(IReadOnlyList<string> entries, GeoIndex index, CancellationToken ct) =>
        ResolveAsync(entries, index, false, ct);

    /// <summary>
    /// Returns the ranges the entries stand for, what each of them gave and the ones that gave none; names answered
    /// with stand-in addresses give no range.
    /// </summary>
    public async Task<TemplateResolution> ResolveAsync(
        IReadOnlyList<string> entries,
        GeoIndex index,
        bool standIns,
        CancellationToken ct,
        ClientTemplate? previous = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(index);

        var found = new Dictionary<string, List<AwgAllowedIp>>(StringComparer.Ordinal);
        var named = new Dictionary<string, Question[]>(StringComparer.Ordinal);
        var stood = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (found.ContainsKey(entry))
            {
                continue;
            }

            var ranges = new List<AwgAllowedIp>();
            found[entry] = ranges;
            var rule = TemplateList.Rule(entry);
            if (rule is null)
            {
                continue;
            }

            if (rule.Kind == GeoRuleKind.Cidr)
            {
                ranges.Add(AwgAllowedIp.Parse(rule.Value));
            }
            else if (rule.Kind == GeoRuleKind.GeoIp)
            {
                ranges.AddRange(index.Cidrs(rule.Value).Select(Range).OfType<AwgAllowedIp>());
            }
            else if (standIns)
            {
                stood.Add(entry);
            }
            else
            {
                var source = _forEntry?.Invoke(entry) ?? _upstream;
                var policy = TemplateDnsRules.Source(TemplateDnsRules.Choice(previous?.RoutingDns, entry));
                var names = rule.Kind == GeoRuleKind.Domain ? [rule.Value.ToLowerInvariant()] : Names(index.Domains(rule.Value));
                named[entry] = [.. names.Select(name => new Question(source, policy, name))];
            }
        }

        var (snapshot, count, failed) = await ResolveNamesAsync(named, found, previous, ct).ConfigureAwait(false);
        var legacy = snapshot?.LegacyRanges ?? [];
        var kept = entries.Distinct(StringComparer.Ordinal).ToArray();

        return new TemplateResolution(
            Written(found.Values.SelectMany(ranges => ranges).Concat(legacy.Select(AwgAllowedIp.Parse))),
            [.. kept.Where(entry => found[entry].Count == 0 && !stood.Contains(entry))],
            [.. kept.Select(entry => new TemplatePart(entry, Written(found[entry])))])
        {
            DnsQueries = count,
            DnsFailures = failed,
            Snapshot = snapshot,
        };
    }

    private static async Task<(TemplateDnsSnapshot? Snapshot, int Count, int Failed)> ResolveNamesAsync(
        Dictionary<string, Question[]> named,
        Dictionary<string, List<AwgAllowedIp>> found,
        ClientTemplate? previous,
        CancellationToken ct)
    {
        if (named.Count == 0)
        {
            return (null, 0, 0);
        }

        var questions = named.Values.SelectMany(one => one).Distinct().Take(MaxNames);
        var queries = questions.SelectMany(question => new[]
        {
            new Query(question, DnsRecordType.A),
            new Query(question, DnsRecordType.Aaaa),
        }).ToArray();
        var answers = await AskAllAsync(queries, previous is not null, ct).ConfigureAwait(false);
        var saved = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var rangesByName = new Dictionary<Question, List<AwgAllowedIp>>();
        var failed = 0;
        for (var i = 0; i < queries.Length; i++)
        {
            var query = queries[i];
            var key = query.Key;
            if (!rangesByName.TryGetValue(query.Question, out var ranges))
            {
                ranges = [];
                rangesByName.Add(query.Question, ranges);
            }

            if (answers[i] is { } addresses)
            {
                var current = addresses.Where(Destined).Select(address => new AwgAllowedIp(address, Width(address))).ToArray();
                saved[key] = [.. current.Select(address => address.ToString())];
                ranges.AddRange(current);
                continue;
            }

            failed++;
            if (previous?.DnsSnapshot?.Answers.TryGetValue(key, out var old) == true)
            {
                saved[key] = old;
                ranges.AddRange(old.Select(AwgAllowedIp.Parse));
            }
        }

        foreach (var (entry, asked) in named)
        {
            foreach (var question in asked)
            {
                if (rangesByName.TryGetValue(question, out var ranges))
                {
                    found[entry].AddRange(ranges);
                }
            }
        }

        var legacy = saved.Count < queries.Length
            ? previous?.DnsSnapshot?.LegacyRanges ?? previous?.AllowedIps ?? []
            : [];

        return (new TemplateDnsSnapshot(saved, legacy, failed > 0), queries.Length, failed);
    }

    private static async Task<IPAddress[]?[]> AskAllAsync(Query[] queries, bool retry, CancellationToken ct)
    {
        var answers = new IPAddress[]?[queries.Length];
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(Budget);
        var options = new ParallelOptions { MaxDegreeOfParallelism = Concurrency, CancellationToken = budget.Token };
        try
        {
            var indices = Enumerable.Range(0, queries.Length);
            await Parallel.ForEachAsync(indices, options, AskAsync).ConfigureAwait(false);
            if (retry)
            {
                var missing = indices.Where(i => answers[i] is null).ToArray();
                await Parallel.ForEachAsync(missing, options, AskAsync).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
        }

        ct.ThrowIfCancellationRequested();
        return answers;

        async ValueTask AskAsync(int i, CancellationToken token)
        {
            var (question, kind) = queries[i];
            answers[i] = DnsLookup.Ascii(question.Name) is { } name
                ? await DnsLookup.AskFamilyAsync(question.Upstream, name, kind, token).ConfigureAwait(false)
                : [];
        }
    }

    private static IReadOnlyList<string> Written(IEnumerable<AwgAllowedIp> ranges) =>
        [.. RangeMerge.Merge(ranges).Select(range => range.ToString())];

    private readonly record struct Question(IDnsUpstream Upstream, string Policy, string Name);

    private readonly record struct Query(Question Question, DnsRecordType Kind)
    {
        public string Key => $"{Kind}:{Question.Name}:{Question.Policy}";
    }

    private static IReadOnlyList<string> Names(IReadOnlyList<GeoDomain> domains) =>
    [
        .. domains
            .Where(domain => domain.Kind is GeoDomainKind.Domain or GeoDomainKind.Full)
            .Select(domain => domain.Value.ToLowerInvariant())
    ];

    // A name may answer with a stub no packet goes to through a tunnel: the machine itself, no address at all, a link
    // of its own, a group, the reserved block or the broadcast. A private address stays, a name of an inner resolver
    // may lead to a host behind the server.
    private static bool Destined(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            return Destined(address.MapToIPv4());
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !address.Equals(IPAddress.IPv6Any)
                && !address.Equals(IPAddress.IPv6Loopback)
                && !address.IsIPv6LinkLocal
                && !address.IsIPv6Multicast;
        }

        var bytes = address.GetAddressBytes();

        return bytes[0] is not (0 or 127) and < 224 && !(bytes[0] == 169 && bytes[1] == 254);
    }

    private static AwgAllowedIp? Range(string cidr) => AwgAllowedIp.TryParse(cidr, out var range) ? range : null;

    private static byte Width(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)128 : (byte)32;
}
