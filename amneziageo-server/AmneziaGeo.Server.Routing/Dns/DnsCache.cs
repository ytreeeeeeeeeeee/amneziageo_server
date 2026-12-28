using System.Collections.Concurrent;
using System.Globalization;

namespace AmneziaGeo.Server.Routing.Dns;

/// <summary>
/// Holds back the answers the resolver already has.
/// </summary>
public sealed class DnsCache
{
    private readonly ConcurrentDictionary<string, Held> _held = new(StringComparer.Ordinal);
    private readonly Lock _updates = new();
    private readonly SortedSet<(DateTimeOffset Until, string Key)> _deadlines = new(
        Comparer<(DateTimeOffset Until, string Key)>.Create(static (left, right) =>
        {
            var order = left.Until.CompareTo(right.Until);
            return order != 0 ? order : StringComparer.Ordinal.Compare(left.Key, right.Key);
        }));

    private readonly TimeProvider _time;

    private readonly int _size;

    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(1);

    /// <summary>
    /// ctor
    /// </summary>
    public DnsCache(int size, TimeProvider? time = null)
    {
        _size = size;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// How many answers are held back.
    /// </summary>
    public int Count => _held.Count;

    /// <summary>
    /// Returns the answer to a question marked with the number the asking side used, or null.
    /// </summary>
    public byte[]? Take(string question, DnsRecordType type, ushort id, string scope = "", bool onFailure = false)
    {
        var key = Key(question, type, scope);
        if (_size == 0 || !_held.TryGetValue(key, out var found))
        {
            return null;
        }

        var now = _time.GetUtcNow();
        var left = found.Until - now;
        if (left <= -Grace)
        {
            lock (_updates)
            {
                if (_held.TryRemove(new KeyValuePair<string, Held>(key, found)))
                {
                    _deadlines.Remove((found.Until, key));
                }
            }

            return null;
        }

        if (left <= TimeSpan.Zero && (!onFailure || !found.CanRetry))
        {
            return null;
        }

        var answer = found.Answer.ToArray();
        DnsMessage.Stamp(answer, id);
        DnsMessage.LimitTtl(answer, (uint)Math.Max(0, left.TotalSeconds), (uint)Math.Max(0, (now - found.Since).TotalSeconds));

        return answer;
    }

    /// <summary>
    /// Holds an answer back for as long as it stays good.
    /// </summary>
    public void Keep(string question, DnsRecordType type, ReadOnlySpan<byte> answer, TimeSpan lifetime, string scope = "", bool canRetry = false)
    {
        if (_size == 0 || lifetime <= TimeSpan.Zero || question.Length == 0)
        {
            return;
        }

        var key = Key(question, type, scope);
        var bytes = answer.ToArray();
        lock (_updates)
        {
            var now = _time.GetUtcNow();
            var until = now + lifetime;
            if (_deadlines.Count >= _size)
            {
                while (_deadlines.Count > 0 && _deadlines.Min.Until <= now)
                {
                    var expired = _deadlines.Min.Key;
                    Remove(expired);
                }
            }

            if (_held.TryGetValue(key, out var previous))
            {
                _deadlines.Remove((previous.Until, key));
            }
            else if (_deadlines.Count > 0 && _deadlines.Count >= _size)
            {
                var earliest = _deadlines.Min.Key;
                Remove(earliest);
            }

            _held[key] = new Held(bytes, now, until, canRetry);
            _deadlines.Add((until, key));
        }
    }

    /// <summary>
    /// Drops every answer held back.
    /// </summary>
    public void Clear()
    {
        lock (_updates)
        {
            _held.Clear();
            _deadlines.Clear();
        }
    }

    internal void Forget(string name, DnsRecordType type, string scope)
    {
        var key = Key(name, type, scope);
        lock (_updates)
        {
            Remove(key);
        }
    }

    private void Remove(string key)
    {
        if (_held.TryRemove(key, out var entry))
        {
            _deadlines.Remove((entry.Until, key));
        }
    }

    private static string Key(string question, DnsRecordType type, string scope) =>
        scope + "\0" + ((int)type).ToString(CultureInfo.InvariantCulture) + "|" + question.ToLowerInvariant();

    private readonly record struct Held(byte[] Answer, DateTimeOffset Since, DateTimeOffset Until, bool CanRetry);
}
