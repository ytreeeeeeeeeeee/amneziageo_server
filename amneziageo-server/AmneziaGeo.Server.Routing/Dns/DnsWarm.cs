using System.Net;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Routing.Dns;

/// <summary>
/// One name of a rule and the rule it fills the set of.
/// </summary>
/// <param name="Rule">The number of the rule.</param>
/// <param name="Name">The name to ask about.</param>
public sealed record DnsWarmName(long Rule, string Name);

/// <summary>
/// Asks about the names of the rules before a client does.
/// </summary>
public static class DnsWarm
{
    public sealed record Answer(DnsWarmName Name, IPAddress Address, uint Ttl, DateTimeOffset Received);

    /// <summary>
    /// How many names of one rule are asked about.
    /// </summary>
    public const int MaxPerRule = 256;

    private const int Parallel = 8;

    private static readonly TimeSpan Miss = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan MissTop = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Returns how long a name that answered stands before it is asked about again.
    /// </summary>
    public static TimeSpan Rest(TimeSpan lifetime) => lifetime / 2 > Miss ? lifetime / 2 : Miss;

    /// <summary>
    /// Returns how long a name that did not answer waits before it is asked about again.
    /// </summary>
    public static TimeSpan Again(int misses, TimeSpan lifetime)
    {
        var wait = Miss * (1 << (Math.Clamp(misses, 1, 6) - 1));
        var rest = Rest(lifetime);
        var top = rest < MissTop ? rest : MissTop;

        return wait < top ? wait : top;
    }

    /// <summary>
    /// Returns the names the rules of a plan match by, rule by rule.
    /// </summary>
    public static IReadOnlyList<DnsWarmName> Names(RoutePlan? plan)
    {
        if (plan is null)
        {
            return [];
        }

        return
        [
            .. plan.Legs
                .Where(leg => leg.IsOnHost && leg.Domains.Count > 0)
                .SelectMany(leg => leg.Domains
                    .Where(domain => domain.Kind is GeoDomainKind.Domain or GeoDomainKind.Full)
                    .Take(MaxPerRule)
                    .Select(domain => new DnsWarmName(leg.Rule.Id, domain.Value.ToLowerInvariant())))
                .Distinct()
        ];
    }

    /// <summary>
    /// Returns what the names answered with, asked through the upstream given.
    /// </summary>
    public static async Task<IReadOnlyList<Answer>> AskAsync(
        IDnsUpstream upstream,
        IReadOnlyList<DnsWarmName> names,
        CancellationToken ct,
        Func<DnsWarmName, IDnsUpstream>? select = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(upstream);
        ArgumentNullException.ThrowIfNull(names);

        using var gate = new SemaphoreSlim(Parallel);
        var answers = await Task.WhenAll(names.Select(one => OneAsync(select?.Invoke(one) ?? upstream, one, gate, time ?? TimeProvider.System, ct))).ConfigureAwait(false);

        return [.. answers.SelectMany(found => found)];
    }

    private static async Task<IReadOnlyList<Answer>> OneAsync(
        IDnsUpstream upstream,
        DnsWarmName name,
        SemaphoreSlim gate,
        TimeProvider time,
        CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (DnsLookup.Ascii(name.Name) is not { } ascii)
            {
                return [];
            }

            var found = new List<Answer>();
            foreach (var kind in new[] { DnsRecordType.A, DnsRecordType.Aaaa })
            {
                var response = await DnsLookup.AskRecordsAsync(upstream, ascii, kind, ct).ConfigureAwait(false);
                if (response is not { Code: 0 })
                {
                    continue;
                }

                var received = time.GetUtcNow();
                foreach (var record in response.Answers)
                {
                    if (record.Type == kind && record.Address is { } address)
                    {
                        found.Add(new Answer(name, address, response.Lifetime, received));
                    }
                }
            }

            return found;
        }
        finally
        {
            gate.Release();
        }
    }
}
