using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Routing.Dns;

public sealed class DnsFailureReport(
    Func<RoutePlan?> plan, TimeProvider? time = null, Func<DnsRouteFailure, bool>? record = null)
{
    internal event Action? Changed;

    internal const int Limit = 256;

    private const int Checks = 3;

    internal static readonly TimeSpan Spacing = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan LogInterval = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private readonly Dictionary<string, Observation> _observations = new(StringComparer.Ordinal);

    private readonly Lock _sync = new();

    private RoutePlan? _held;

    private long _number;

    public IReadOnlyList<DnsRouteFailure> Read()
    {
        lock (_sync)
        {
            Current();
            return [.. _observations.Values.Select(one => one.Failure).OfType<DnsRouteFailure>()
                .OrderBy(one => one.Source.Name, StringComparer.Ordinal).ThenBy(one => one.Key, StringComparer.Ordinal)];
        }
    }

    internal long Begin() => Interlocked.Increment(ref _number);

    internal void Write(DnsPath? path, long number, string? detail, bool persistent = false)
    {
        if (path is null)
        {
            return;
        }

        lock (_sync)
        {
            Current();
            var key = path.Key;
            var matching = ReferenceEquals(path.Plan, _held) ? path : DnsRouting.Recheck(_held, path).Path;
            if (matching is null || key != matching.Key)
            {
                return;
            }

            if (_observations.TryGetValue(key, out var previous))
            {
                if (previous.Number > number)
                {
                    return;
                }
            }
            else if (_observations.Count >= Limit)
            {
                var oldest = _observations.Where(one => one.Value.Failure is null).MinBy(one => one.Value.Number);
                if (oldest.Key is null)
                {
                    if (detail is null)
                    {
                        return;
                    }

                    oldest = _observations.MinBy(one => one.Value.Number);
                }

                if (oldest.Value.Number > number)
                {
                    return;
                }

                _observations.Remove(oldest.Key);
            }

            var observed = Observed(matching, number, detail, previous, persistent);
            _observations[key] = observed;
            if (previous?.Failure?.JournalReference == observed.Failure?.JournalReference
                && previous?.Failure?.Severity == observed.Failure?.Severity
                && previous?.Failure?.Detail == observed.Failure?.Detail)
            {
                return;
            }
        }

        Changed?.Invoke();
    }

    internal bool Failed(string key)
    {
        lock (_sync)
        {
            return _observations.TryGetValue(key, out var observation) && observation.Failure is not null;
        }
    }

    private void Current()
    {
        var current = plan();
        if (ReferenceEquals(_held, current))
        {
            return;
        }

        foreach (var (key, observation) in _observations)
        {
            var matching = DnsRouting.Recheck(current, observation.Path).Path;
            if (matching is null || key != matching.Key)
            {
                _observations.Remove(key);
            }
            else
            {
                _observations[key] = observation with
                {
                    Path = matching,
                    Failure = observation.Failure is { } failure
                        ? matching.Failure(failure.Detail, failure.Severity, failure.JournalReference)
                        : null,
                };
            }
        }

        _held = current;
    }

    private Observation Observed(DnsPath path, long number, string? detail, Observation? previous, bool persistent)
    {
        var now = _time.GetUtcNow();
        var logged = previous?.Logged;
        var loggedAt = previous?.LoggedAt ?? DateTimeOffset.MinValue;
        if (detail is null)
        {
            return new Observation(path, number, 0, now, null, logged, loggedAt);
        }

        var counted = previous is not { Misses: > 0 } || now - previous.Checked >= Spacing;
        var misses = Math.Min(Checks, (previous?.Misses ?? 0) + (counted ? 1 : 0));
        var severity = persistent || path.Fault is not null || misses == Checks || previous?.Failure?.Severity == "error"
            ? "error"
            : "warning";
        var publish = record is not null && (logged is null
            || severity != logged.Severity || detail != logged.Detail || now - loggedAt >= LogInterval);
        var failure = path.Failure(detail, severity, publish ? Guid.NewGuid() : logged?.JournalReference);
        if (publish)
        {
            if (record!(failure))
            {
                logged = failure;
                loggedAt = now;
            }
            else
            {
                failure = failure with { JournalReference = null };
                logged = null;
            }
        }

        return new Observation(path, number, misses, counted ? now : previous!.Checked, failure, logged, loggedAt);
    }

    private sealed record Observation(
        DnsPath Path,
        long Number,
        int Misses,
        DateTimeOffset Checked,
        DnsRouteFailure? Failure,
        DnsRouteFailure? Logged,
        DateTimeOffset LoggedAt);
}
