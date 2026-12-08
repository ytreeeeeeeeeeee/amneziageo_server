using System.Globalization;
using System.Net;
using System.Net.Sockets;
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
    IReadOnlyList<TemplatePart> Parts);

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

    private const int Parallel = 16;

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
        CancellationToken ct)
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
                var names = rule.Kind == GeoRuleKind.Domain ? [rule.Value.ToLowerInvariant()] : Names(index.Domains(rule.Value));
                named[entry] = [.. names.Select(name => new Question(source, name))];
            }
        }

        var questions = named.Values.SelectMany(one => one).Distinct().Take(MaxNames).ToArray();
        var answers = await AskAllAsync(questions, ct).ConfigureAwait(false);
        foreach (var (entry, asked) in named)
        {
            found[entry].AddRange(asked
                .SelectMany(question => answers.TryGetValue(question, out var addresses) ? addresses : [])
                .Where(Destined)
                .Select(address => new AwgAllowedIp(address, Width(address))));
        }

        var kept = entries.Distinct(StringComparer.Ordinal).ToArray();

        return new TemplateResolution(
            Written(found.Values.SelectMany(ranges => ranges)),
            [.. kept.Where(entry => found[entry].Count == 0 && !stood.Contains(entry))],
            [.. kept.Select(entry => new TemplatePart(entry, Written(found[entry])))]);
    }

    private async Task<Dictionary<Question, IReadOnlyList<IPAddress>>> AskAllAsync(Question[] questions, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(Parallel);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(Budget);
        var answers = await Task.WhenAll(questions.Select(question => OneAsync(question, gate, budget.Token))).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var found = new Dictionary<Question, IReadOnlyList<IPAddress>>();
        for (var at = 0; at < questions.Length; at++)
        {
            found[questions[at]] = answers[at];
        }

        return found;
    }

    private async Task<IReadOnlyList<IPAddress>> OneAsync(Question question, SemaphoreSlim gate, CancellationToken ct)
    {
        try
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return [];
        }

        try
        {
            return await DnsLookup.AskAsync(question.Upstream, question.Name, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        finally
        {
            gate.Release();
        }
    }

    private static IReadOnlyList<string> Written(IEnumerable<AwgAllowedIp> ranges) =>
        [.. RangeMerge.Merge(ranges).Select(range => range.ToString())];

    private readonly record struct Question(IDnsUpstream Upstream, string Name);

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
