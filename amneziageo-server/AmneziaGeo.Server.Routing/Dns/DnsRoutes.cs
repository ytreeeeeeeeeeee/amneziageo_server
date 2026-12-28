using System.Net;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Routing.Dns;

/// <summary>
/// Keeps upstream connections by DNS policy.
/// </summary>
public sealed class DnsRoutes : IDnsUpstream, IDisposable
{
    public const int MaxPools = 128;

    private readonly Func<RoutePlan?> _plan;

    private readonly Func<DnsResolution, IDnsUpstream> _create;

    private readonly DnsFailureReport _failures;

    private readonly Dictionary<string, Pool> _pools = new(StringComparer.Ordinal);

    private readonly Lock _sync = new();

    private long _turn;

    private RoutePlan? _checked;

    private HashSet<string> _checkedPaths = new(StringComparer.Ordinal);

    private bool _closed;

    private string? _fault;

    /// <summary>
    /// ctor
    /// </summary>
    public DnsRoutes(
        Func<RoutePlan?> plan,
        Func<IReadOnlyList<string>, uint, IDnsUpstream>? create = null,
        TimeSpan? wait = null,
        DnsFailureReport? failures = null)
    {
        _plan = plan;
        _failures = failures ?? new DnsFailureReport(plan);
        _create = create is null
            ? selected => new DnsUpstream(selected.Servers, wait ?? DnsDefaults.Wait, () => selected.Way.Mark,
                device: selected.Device, sourceAddresses: selected.SourceAddresses)
            : selected => create(selected.Servers, selected.Way.Mark!.Value);
    }

    public string? Fault => Volatile.Read(ref _fault);

    public IReadOnlyList<DnsRouteFailure> Failures => _failures.Read();

    public DnsResolution Select(string name, IPAddress? client = null, string? inbound = null)
    {
        var plan = _plan();
        if (string.IsNullOrEmpty(inbound))
        {
            inbound = client is null ? null : plan?.DnsOriginLookup.Find(client);
        }

        var selected = DnsRouting.Select(plan, name, client, inbound, Interlocked.Increment(ref _turn));
        if (selected.Way.Fault is { } fault)
        {
            Volatile.Write(ref _fault, fault.Message);
            _failures.Write(selected.Path, _failures.Begin(), fault.Message);
        }

        return selected;
    }

    public IDnsUpstream ForClient(string name, IPAddress? client = null, string? inbound = null) =>
        new Bound(this, Select(name, client, inbound));

    public Task<IReadOnlyList<IPAddress>> CheckClientAsync(
        string name, IPAddress? client, string? inbound, CancellationToken ct) =>
        CheckAsync(Select(name, client, inbound), name, ct);

    public Task CheckAppliedAsync(RoutePlan plan, CancellationToken ct, bool retryFailures = false, bool force = false)
    {
        if (!force && !retryFailures && ReferenceEquals(_checked, plan))
        {
            return Task.CompletedTask;
        }

        var paths = DnsRouting.Applied(plan)
            .SelectMany(one => one.Alternates.Prepend(one))
            .Where(one => one.Path is not null).DistinctBy(one => one.Path!.Key).ToArray();
        var pending = paths.Where(one => force || !_checkedPaths.Contains(one.Path!.Key)
            || (retryFailures && _failures.Failed(one.Path!.Key))).ToArray();
        _checkedPaths = paths.Select(one => one.Path!.Key).ToHashSet(StringComparer.Ordinal);
        _checked = plan;

        return Parallel.ForEachAsync(pending, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            async (selected, token) => await CheckAsync(selected with { Alternates = [] }, DnsRouting.CheckName, token).ConfigureAwait(false));
    }

    private async Task<IReadOnlyList<IPAddress>> CheckAsync(DnsResolution selected, string name, CancellationToken ct)
    {
        if (selected.Way.Fault is { } fault)
        {
            _failures.Write(selected.Path, _failures.Begin(), fault.Message);
            return [];
        }

        var check = new Check(this, selected);
        var addresses = await DnsLookup.AskAsync(check, name, ct).ConfigureAwait(false);
        if (check.Misses == 2 && !ct.IsCancellationRequested)
        {
            _failures.Write(selected.Path, check.Number, check.Detail, persistent: true);
        }

        return addresses;
    }

    public IDnsUpstream ForRule(DnsWarmName name) => new Bound(this,
        DnsRouting.Select(_plan(), name.Name, turn: Interlocked.Increment(ref _turn), rule: name.Rule));

    public IDnsUpstream ForResolution(DnsResolution selected) => new Bound(this, selected);

    public Task<byte[]?> AskAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct)
    {
        var message = DnsMessage.Read(question.Span);

        return message is null || message.IsResponse
            ? Task.FromResult<byte[]?>(null)
            : AskAsync(Select(message.Question), question, stream, ct);
    }

    public Task<byte[]?> AskAsync(DnsResolution selected, ReadOnlyMemory<byte> question, bool stream, CancellationToken ct) =>
        AskAsync(selected, question, stream, ct, null);

    private async Task<byte[]?> AskAsync(
        DnsResolution selected, ReadOnlyMemory<byte> question, bool stream, CancellationToken ct, Check? check)
    {
        var result = await AskOneAsync(selected, question, stream, ct, check).ConfigureAwait(false);
        foreach (var alternate in selected.Alternates)
        {
            if (result is not null)
            {
                break;
            }

            result = await AskOneAsync(alternate, question, stream, ct, null).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<byte[]?> AskOneAsync(DnsResolution selected, ReadOnlyMemory<byte> question, bool stream, CancellationToken ct, Check? check)
    {
        if (selected.Way.Fault is { } fault)
        {
            Volatile.Write(ref _fault, fault.Message);
            _failures.Write(selected.Path, _failures.Begin(), fault.Message);

            return null;
        }

        var pool = Take(selected);
        if (pool is null)
        {
            return null;
        }

        var number = _failures.Begin();
        try
        {
            var answer = await pool.Upstream.AskAsync(question, stream, ct).ConfigureAwait(false);
            var upstream = pool.Upstream as DnsUpstream;
            var detail = answer is null ? upstream?.Fault ?? $"no name server answers through '{selected.Way.Outbound}'" : null;
            Volatile.Write(ref _fault, detail);
            if (!ct.IsCancellationRequested)
            {
                var failure = answer is null ? upstream?.LastFailure ?? detail : null;
                _failures.Write(selected.Path, number, failure);
                if (failure is not null)
                {
                    check?.Missed(number, failure);
                }
            }

            return answer;
        }
        finally
        {
            Release(selected.Key, pool);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _closed = true;
            foreach (var pair in _pools.Where(pair => pair.Value.Users == 0).ToArray())
            {
                _pools.Remove(pair.Key);
                (pair.Value.Upstream as IDisposable)?.Dispose();
            }
        }
    }

    private Pool? Take(DnsResolution selected)
    {
        lock (_sync)
        {
            if (_closed || selected.Way.Mark is null || selected.Servers.Count == 0)
            {
                return null;
            }

            if (_pools.TryGetValue(selected.Key, out var held))
            {
                held.Users++;
                held.Seen = Environment.TickCount64;

                return held;
            }

            if (_pools.Count >= MaxPools)
            {
                var spare = _pools.Where(pair => pair.Value.Users == 0).OrderBy(pair => pair.Value.Seen).FirstOrDefault();
                if (spare.Value is null)
                {
                    Volatile.Write(ref _fault, "all DNS connection pools are busy");

                    return null;
                }

                _pools.Remove(spare.Key);
                (spare.Value.Upstream as IDisposable)?.Dispose();
            }

            var added = new Pool(_create(selected));
            _pools.Add(selected.Key, added);

            return added;
        }
    }

    private void Release(string key, Pool pool)
    {
        lock (_sync)
        {
            pool.Users--;
            if (_closed && pool.Users == 0)
            {
                _pools.Remove(key);
                (pool.Upstream as IDisposable)?.Dispose();
            }
        }
    }

    private sealed class Pool(IDnsUpstream upstream)
    {
        public IDnsUpstream Upstream { get; } = upstream;

        public int Users { get; set; } = 1;

        public long Seen { get; set; } = Environment.TickCount64;
    }

    private sealed class Check(DnsRoutes routes, DnsResolution selected) : IDnsUpstream
    {
        internal int Misses { get; private set; }

        internal long Number { get; private set; }

        internal string? Detail { get; private set; }

        internal void Missed(long number, string detail)
        {
            Misses++;
            Number = number;
            Detail = detail;
        }

        public async Task<byte[]?> AskAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct)
        {
            if (Misses > 0)
            {
                await Task.Delay(DnsFailureReport.Spacing, ct).ConfigureAwait(false);
            }

            return await routes.AskAsync(selected, question, stream, ct, this).ConfigureAwait(false);
        }
    }

    private sealed class Bound(DnsRoutes routes, DnsResolution selected) : IDnsUpstream
    {
        public Task<byte[]?> AskAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct) =>
            routes.AskAsync(selected, question, stream, ct);
    }
}
