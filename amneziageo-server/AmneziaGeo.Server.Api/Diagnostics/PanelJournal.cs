using System.Threading.Channels;
using AmneziaGeo.Server.Core.Diagnostics;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Diagnostics;

/// <summary>
/// Keeps the latest records the panel writes to its log and hands each one on to the file of the journal.
/// </summary>
public sealed class PanelJournal : ILoggerProvider
{
    private readonly Lock _sync = new();

    private readonly JournalEntry[] _entries;

    private readonly TimeProvider _time;

    private readonly Channel<JournalEntry> _waiting;

    private volatile LogLevel _minimumLevel = LogLevel.Information;

    private int _next;

    private int _count;

    private long _dropped;

    private volatile bool _handing = true;

    /// <summary>
    /// ctor
    /// </summary>
    public PanelJournal(int capacity, TimeProvider time, int waiting = JournalDefaults.Queue)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(waiting, 1);
        ArgumentNullException.ThrowIfNull(time);

        _entries = new JournalEntry[capacity];
        _time = time;
        _waiting = Channel.CreateBounded<JournalEntry>(new BoundedChannelOptions(waiting)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    public LogLevel MinimumLevel
    {
        get => _minimumLevel;
        internal set => _minimumLevel = value;
    }

    internal bool Accepts(LogLevel level) => level >= _minimumLevel && level < LogLevel.None;

    internal static LogLevel? Level(string? name) =>
        Enum.TryParse<LogLevel>(name, true, out var level) && level is >= LogLevel.Trace and < LogLevel.None
            && string.Equals(name, level.ToString(), StringComparison.OrdinalIgnoreCase)
            ? level
            : null;

    /// <summary>
    /// The records that wait for the file of the journal.
    /// </summary>
    public ChannelReader<JournalEntry> Waiting => _waiting.Reader;

    /// <summary>
    /// How many records never reached the line to the file.
    /// </summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>
    /// Returns the kept records, the latest first.
    /// </summary>
    public IReadOnlyList<JournalEntry> Latest()
    {
        lock (_sync)
        {
            return Held();
        }
    }

    internal IReadOnlyList<JournalEntry> Filter(JournalRecords? records, LogLevel level, bool orHigher = false)
    {
        var names = orHigher
            ? Enum.GetValues<LogLevel>()
                .Where(item => item >= level && item < LogLevel.None)
                .Select(item => item.ToString()).ToArray()
            : [level.ToString()];
        var recent = Latest().Where(entry => names.Contains(entry.Level)).ToList();
        if (recent.Count >= JournalDefaults.View || records is null || !File.Exists(records.Location))
        {
            return recent;
        }

        // Match each buffered event once at the timestamp precision of SQLite.
        var seen = recent.CountBy(entry => entry with
        {
            Time = DateTimeOffset.FromUnixTimeMilliseconds(entry.Time.ToUnixTimeMilliseconds()),
        }).ToDictionary();

        foreach (var entry in records.Latest(JournalDefaults.View, names))
        {
            if (seen.TryGetValue(entry, out var count) && count > 0)
            {
                seen[entry] = count - 1;
                continue;
            }

            recent.Add(entry);
            if (recent.Count == JournalDefaults.View)
            {
                break;
            }
        }

        return recent;
    }

    /// <summary>
    /// Returns the kept record with the requested reference.
    /// </summary>
    public JournalEntry? Find(Guid reference)
    {
        lock (_sync)
        {
            for (var back = 1; back <= _count; back++)
            {
                var entry = _entries[(_next - back + _entries.Length) % _entries.Length];
                if (entry.Reference == reference)
                {
                    return entry;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Keeps a record in place of the oldest one once the journal is full and puts it in line for the file.
    /// </summary>
    public bool Keep(JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Level(entry.Level) is { } level && Keep(entry, level);
    }

    internal bool Keep(JournalEntry entry, LogLevel level)
    {
        if (!Accepts(level))
        {
            return false;
        }

        lock (_sync)
        {
            Put(entry);
        }

        if (_handing && !_waiting.Writer.TryWrite(entry))
        {
            Interlocked.Increment(ref _dropped);
        }

        return true;
    }

    /// <summary>
    /// Puts the records read back from the file, the newest first, behind the ones kept since the start.
    /// </summary>
    public void Recall(IReadOnlyList<JournalEntry> older)
    {
        ArgumentNullException.ThrowIfNull(older);

        lock (_sync)
        {
            var merged = Held().Concat(older).Take(_entries.Length).Reverse().ToList();
            Array.Clear(_entries);
            _next = 0;
            _count = 0;
            foreach (var entry in merged)
            {
                Put(entry);
            }
        }
    }

    /// <summary>
    /// Stops putting records in line for the file and counts the waiting ones as dropped.
    /// </summary>
    public void StopHanding()
    {
        _handing = false;
        while (_waiting.Reader.TryRead(out _))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new JournalLogger(this, categoryName, _time);

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    private List<JournalEntry> Held()
    {
        var held = new List<JournalEntry>(_count);
        for (var back = 1; back <= _count; back++)
        {
            held.Add(_entries[(_next - back + _entries.Length) % _entries.Length]);
        }

        return held;
    }

    private void Put(JournalEntry entry)
    {
        _entries[_next] = entry;
        _next = (_next + 1) % _entries.Length;
        _count = Math.Min(_count + 1, _entries.Length);
    }
}

/// <summary>
/// Writes the records of one category into the journal of the panel.
/// </summary>
internal sealed class JournalLogger : ILogger
{
    private readonly PanelJournal _journal;

    private readonly string _category;

    private readonly TimeProvider _time;

    /// <summary>
    /// ctor
    /// </summary>
    public JournalLogger(PanelJournal journal, string category, TimeProvider time)
    {
        _journal = journal;
        _category = Cut(category, JournalDefaults.LongestCategory);
        _time = time;
    }

    /// <inheritdoc/>
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    /// <inheritdoc/>
    public bool IsEnabled(LogLevel logLevel) => _journal.Accepts(logLevel);

    /// <inheritdoc/>
    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);

        if (!IsEnabled(logLevel))
        {
            return;
        }

        var fault = exception is null ? string.Empty : exception.GetType().Name + ": " + exception.Message;
        _journal.Keep(new JournalEntry(
            _time.GetUtcNow(),
            logLevel.ToString(),
            _category,
            Cut(formatter(state, exception), JournalDefaults.LongestMessage),
            Cut(fault, JournalDefaults.LongestFault)), logLevel);
    }

    private static string Cut(string text, int longest) => text.Length <= longest ? text : text[..longest];
}
