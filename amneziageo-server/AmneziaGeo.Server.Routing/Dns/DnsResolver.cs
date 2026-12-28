using System.Net;
using System.Net.Sockets;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Routing.Dns;

/// <summary>
/// Answers one question of a client and feeds the sets of the rules.
/// </summary>
public sealed class DnsResolver
{
    private readonly IDnsUpstream _upstream;

    private readonly DnsCache _cache;

    private readonly DnsSets _sets;

    private readonly Func<RoutePlan?> _plan;

    private readonly DnsSettings _settings;

    private readonly DnsState _state;

    private readonly Func<CancellationToken, Task> _land;

    private readonly Action<IPAddress?, DnsMessage>? _heard;

    private readonly DnsStandIns? _standIns;

    private readonly Func<IPAddress, DomainMatcher?>? _standing;

    private readonly DnsRoutes? _routes;

    private readonly Lock _sync = new();

    private RoutePlan? _seen;

    private DnsNames _names = DnsNames.Build(null);

    /// <summary>
    /// ctor
    /// </summary>
    public DnsResolver(
        IDnsUpstream upstream,
        DnsCache cache,
        DnsSets sets,
        Func<RoutePlan?> plan,
        DnsSettings settings,
        DnsState state,
        Func<CancellationToken, Task> land,
        Action<IPAddress?, DnsMessage>? heard = null,
        DnsStandIns? standIns = null,
        Func<IPAddress, DomainMatcher?>? standing = null,
        DnsRoutes? routes = null)
    {
        _routes = routes;
        _upstream = upstream;
        _cache = cache;
        _sets = sets;
        _plan = plan;
        _settings = settings;
        _state = state;
        _land = land;
        _heard = heard;
        _standIns = standIns;
        _standing = standing;
    }

    /// <summary>
    /// Returns the answer to send back, or null when the question is not one.
    /// </summary>
    public Task<byte[]?> AnswerAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct) =>
        AnswerAsync(question, stream, null, ct);

    /// <summary>
    /// Answers a client question.
    /// </summary>
    public async Task<byte[]?> AnswerAsync(ReadOnlyMemory<byte> question, bool stream, IPAddress? client, CancellationToken ct)
    {
        var asked = DnsMessage.Read(question.Span);
        if (asked is null || asked.IsResponse)
        {
            return null;
        }

        _state.Asked();
        var selected = _routes?.Select(asked.Question, client);
        if (selected?.Way.Fault is not null)
        {
            _state.Lost();

            return DnsMessage.Refusal(question.Span, DnsMessage.ServerFailure);
        }

        var scope = selected?.Key ?? string.Empty;
        var held = _cache.Take(asked.Question, asked.Type, asked.Id, scope);
        if (held is not null)
        {
            _state.Held();

            return await TellAsync(question, stream, client, asked, held, DnsMessage.Read(held), ct, scope).ConfigureAwait(false);
        }

        var answer = selected is null
            ? await _upstream.AskAsync(question, stream, ct).ConfigureAwait(false)
            : await _routes!.AskAsync(selected, question, stream, ct).ConfigureAwait(false);
        var read = answer is null ? null : DnsMessage.Read(answer);
        if (answer is null || read?.Code == DnsMessage.ServerFailure)
        {
            _state.Lost();
            var reserve = _cache.Take(asked.Question, asked.Type, asked.Id, scope, onFailure: true);
            if (reserve is not null)
            {
                return await TellAsync(question, stream, client, asked, reserve, DnsMessage.Read(reserve), ct, scope).ConfigureAwait(false);
            }

            return Carried(question, stream, answer ?? DnsMessage.Refusal(question.Span, DnsMessage.ServerFailure));
        }

        if (read is not { IsResponse: true, Code: 0 or 3 } || (answer[2] & 2) != 0)
        {
            return Carried(question, stream, answer);
        }

        if (read.Code == 3)
        {
            _cache.Forget(asked.Question, asked.Type, scope);
            _cache.Forget(asked.Question, DnsRecordType.A, scope);
            _cache.Forget(asked.Question, DnsRecordType.Aaaa, scope);
            return Carried(question, stream, answer);
        }

        var seconds = _settings.Limit(read.Lifetime);
        if (read.Answers.Count > 0)
        {
            DnsMessage.LimitTtl(answer, seconds);
        }

        if (seconds > 0 && seconds >= _settings.MinTtl)
        {
            var positive = asked.Type is (DnsRecordType.A or DnsRecordType.Aaaa) && read.Addresses.Any();
            _cache.Keep(asked.Question, asked.Type, answer, TimeSpan.FromSeconds(seconds), scope, positive);
        }
        else
        {
            _cache.Forget(asked.Question, asked.Type, scope);
        }

        return await TellAsync(question, stream, client, asked, answer, read, ct, scope).ConfigureAwait(false);
    }

    // Returns the answer as the asking side takes it: whole over a stream, within the size of a datagram otherwise.
    private static byte[] Carried(ReadOnlyMemory<byte> question, bool stream, byte[] answer) =>
        stream ? answer : DnsMessage.Fit(question.Span, answer);

    // Hands the answer to the journal and the sets and returns it the way the client is answered: with the stand-in
    // address where its template takes stand-ins for the name.
    private async Task<byte[]> TellAsync(
        ReadOnlyMemory<byte> question,
        bool stream,
        IPAddress? client,
        DnsMessage asked,
        byte[] answer,
        DnsMessage? read,
        CancellationToken ct,
        string scope = "")
    {
        Heard(client, read);
        var stood = Stood(question.Span, client, asked, read, out var waiting, scope);
        await LandAsync(read, waiting, ct).ConfigureAwait(false);

        return stood ?? Carried(question, stream, answer);
    }

    // Returns the answer with the stand-in address of the name, an empty one for the other kinds of addresses, or
    // null when the client is answered as it is.
    private byte[]? Stood(ReadOnlySpan<byte> question, IPAddress? client, DnsMessage asked, DnsMessage? read, out bool waiting, string scope)
    {
        waiting = false;
        if (_standIns is null
            || client is null
            || read is not { Code: 0 }
            || asked.Type is not (DnsRecordType.A or DnsRecordType.Aaaa or DnsRecordType.Https)
            || _standing?.Invoke(client) is not { } names
            || !Named(names, read))
        {
            return null;
        }

        if (asked.Type != DnsRecordType.A)
        {
            return DnsMessage.Empty(question);
        }

        var real = read.Addresses.Where(address => address.AddressFamily == AddressFamily.InterNetwork).ToArray();
        if (real.Length == 0)
        {
            return null;
        }

        var address = _standIns.Take(asked.Question, real, out waiting, scope, _settings.RouteLifetime(read.Lifetime));

        return DnsMessage.Single(question, address, StandInLife(read));
    }

    private static bool Named(DomainMatcher names, DnsMessage answer) =>
        names.Matches(answer.Question) || answer.Answers.Any(record => names.Matches(record.Name));

    private uint StandInLife(DnsMessage answer) =>
        Math.Min(_settings.Limit(answer.Lifetime), DnsDefaults.StandInSeconds);

    private void Heard(IPAddress? client, DnsMessage? answer)
    {
        if (answer is not null && _heard is not null)
        {
            _heard(client, answer);
        }
    }

    private async Task LandAsync(DnsMessage? answer, bool waiting, CancellationToken ct)
    {
        if (!Spread(answer) && !waiting)
        {
            return;
        }

        try
        {
            await _land(ct).WaitAsync(DnsDefaults.Landing, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
    }

    private bool Spread(DnsMessage? answer)
    {
        if (answer is null || answer.Answers.Count == 0)
        {
            return false;
        }

        var names = Names();
        if (names.Count == 0)
        {
            return false;
        }

        var addresses = answer.Addresses.ToArray();
        if (addresses.Length == 0)
        {
            return false;
        }

        var queued = false;
        var rules = Rules(names, answer);
        foreach (var rule in rules)
        {
            foreach (var address in addresses)
            {
                queued |= _sets.Add(rule, address, _settings.RouteLifetime(answer.Lifetime));
            }
        }

        return queued;
    }

    private static IReadOnlyList<long> Rules(DnsNames names, DnsMessage answer)
    {
        var asked = new List<string> { answer.Question };
        asked.AddRange(answer.Answers.Select(record => record.Name));

        return [.. asked.Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(names.Match).Distinct()];
    }

    private DnsNames Names()
    {
        var plan = _plan();
        lock (_sync)
        {
            if (!ReferenceEquals(plan, _seen))
            {
                _names = DnsNames.Build(plan);
                _seen = plan;
            }

            return _names;
        }
    }
}
