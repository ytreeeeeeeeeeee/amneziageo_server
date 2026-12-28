using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Geo.Files;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Dal;

/// <summary>
/// What managing a geo source produced.
/// </summary>
public enum GeoOutcome
{
    Ok = 0,
    Invalid = 1,
    NameTaken = 2,
    Unknown = 3,
    UrlTaken = 4,
}

/// <summary>
/// The geo source a command produced, and why it was refused.
/// </summary>
public sealed record GeoResult(GeoOutcome Outcome, string Code, string Message, GeoSource? Record)
{
    /// <summary>
    /// Tells whether the command went through.
    /// </summary>
    public bool IsOk => Outcome == GeoOutcome.Ok;

    /// <summary>
    /// Returns the source a command produced.
    /// </summary>
    public static GeoResult Done(GeoSource source) => new(GeoOutcome.Ok, string.Empty, string.Empty, source);

    /// <summary>
    /// Returns a refusal with the reason behind it.
    /// </summary>
    public static GeoResult No(GeoOutcome outcome, string code, string message) => new(outcome, code, message, null);
}

/// <summary>
/// Adds, changes, orders and removes the geo sources the panel holds.
/// </summary>
public sealed class GeoStore
{
    private const string SeedName = "geo";

    private readonly AppDbContext _db;

    private readonly IGeoFileStore _files;

    private readonly TimeProvider _time;

    /// <summary>
    /// ctor
    /// </summary>
    public GeoStore(AppDbContext db, IGeoFileStore files, TimeProvider? time = null)
    {
        _db = db;
        _files = files;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Returns every source the panel holds, in the order they override each other in.
    /// </summary>
    public async Task<IReadOnlyList<GeoSource>> ListAsync(CancellationToken ct)
    {
        var found = await _db.GeoSources.AsNoTracking().OrderBy(source => source.Position).ToListAsync(ct).ConfigureAwait(false);

        return [.. found.Select(Read)];
    }

    /// <summary>
    /// Returns one source, or null when the panel holds none under the number.
    /// </summary>
    public async Task<GeoSource?> FindAsync(long id, CancellationToken ct)
    {
        var found = await _db.GeoSources.AsNoTracking().FirstOrDefaultAsync(source => source.Id == id, ct).ConfigureAwait(false);

        return found is null ? null : Read(found);
    }

    /// <summary>
    /// Adds the standard sources a panel has not been given: every one to a fresh panel, the ones that joined the set
    /// since to a panel seeded before.
    /// </summary>
    public Task<int> SeedAsync(CancellationToken ct) => _db.AloneAsync(() => AddStandardAsync(ct), ct);

    /// <summary>
    /// Restores the standard sources.
    /// </summary>
    public Task<IReadOnlyList<GeoSource>> RestoreDefaultsAsync(CancellationToken ct) => _db.AloneAsync<IReadOnlyList<GeoSource>>(async () =>
    {
        var held = await _db.GeoSources.OrderBy(source => source.Position).ToListAsync(ct).ConfigureAwait(false);
        var restored = new List<GeoSourceEntity>();
        var replacedFiles = new List<string>();
        foreach (var source in GeoDefaults.Sources)
        {
            var entity = held.Find(one => one.DefaultKey == source.Name);
            if (entity is null)
            {
                if (held.Exists(one => SameUrl(one, source)))
                {
                    continue;
                }

                entity = InsertStandard(held, source, _time.GetUtcNow());
            }
            else
            {
                if (!SameUrl(entity, source) || entity.Kind != source.Kind)
                {
                    replacedFiles.Add(entity.Name);
                    Forget(entity);
                }

                var name = held.Exists(one => one != entity && one.Name == source.Name) ? entity.Name : source.Name;
                if (entity.Name != name)
                {
                    replacedFiles.Add(entity.Name);
                    Forget(entity);
                }

                Write(entity, source with { Name = name });
            }

            restored.Add(entity);
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        foreach (var name in replacedFiles.Distinct(StringComparer.Ordinal))
        {
            _files.Remove(name);
        }

        return restored.Select(Read).ToArray();
    }, ct);

    // Adds the standard sources the panel has not been given.
    private async Task<int> AddStandardAsync(CancellationToken ct)
    {
        var seed = await _db.Seeds.FirstOrDefaultAsync(row => row.Name == SeedName, ct).ConfigureAwait(false);
        var held = await _db.GeoSources.OrderBy(source => source.Position).ToListAsync(ct).ConfigureAwait(false);
        var given = seed?.Version ?? (held.Count == 0 ? 0 : 1);
        if (given >= GeoDefaults.Version)
        {
            return 0;
        }

        var now = _time.GetUtcNow();
        var added = 0;
        foreach (var source in GeoDefaults.Sources.Where(source => GeoDefaults.Since(source) > given))
        {
            if (held.Exists(entity => Same(entity, source)))
            {
                continue;
            }

            InsertStandard(held, source, now);
            added++;
        }

        if (seed is null)
        {
            _db.Seeds.Add(new SeedEntity { Name = SeedName, Version = GeoDefaults.Version, UpdatedUtc = now });
        }
        else
        {
            seed.Version = GeoDefaults.Version;
            seed.UpdatedUtc = now;
        }

        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return added;
    }

    /// <summary>
    /// Adds a source, placing it after the ones already held.
    /// </summary>
    public Task<GeoResult> AddAsync(GeoSource draft, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        if (await CheckAsync(draft, 0, ct).ConfigureAwait(false) is { } refusal)
        {
            return refusal;
        }

        var last = await _db.GeoSources.AnyAsync(ct).ConfigureAwait(false)
            ? await _db.GeoSources.MaxAsync(source => source.Position, ct).ConfigureAwait(false)
            : 0;

        var entity = new GeoSourceEntity { CreatedUtc = _time.GetUtcNow(), Position = last + 1 };
        Write(entity, draft);

        _db.GeoSources.Add(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return GeoResult.Done(Read(entity));
    }, ct);

    /// <summary>
    /// Replaces the settings of a source, dropping the stored file when the address changed.
    /// </summary>
    public Task<GeoResult> ChangeAsync(long id, GeoSource draft, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        var entity = await _db.GeoSources.FirstOrDefaultAsync(source => source.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        if (await CheckAsync(draft, id, ct).ConfigureAwait(false) is { } refusal)
        {
            return refusal;
        }

        var moved = !string.Equals(entity.Url, draft.Url.Trim(), StringComparison.OrdinalIgnoreCase);
        var renamed = !string.Equals(entity.Name, draft.Name.Trim(), StringComparison.Ordinal);
        if (moved || renamed)
        {
            _files.Remove(entity.Name);
            Forget(entity);
        }

        Write(entity, draft);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return GeoResult.Done(Read(entity));
    }, ct);

    /// <summary>
    /// Removes a source together with its file.
    /// </summary>
    public Task<GeoResult> RemoveAsync(long id, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        var entity = await _db.GeoSources.FirstOrDefaultAsync(source => source.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        var gone = Read(entity);
        _files.Remove(entity.Name);
        _db.GeoSources.Remove(entity);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return GeoResult.Done(gone);
    }, ct);

    /// <summary>
    /// Moves a source one place up or down the order.
    /// </summary>
    public Task<GeoResult> MoveAsync(long id, bool up, CancellationToken ct, long? targetId = null) => _db.AloneAsync(async () =>
    {
        var all = await _db.GeoSources
            .OrderBy(one => one.Position).ThenBy(one => one.Id).ToListAsync(ct).ConfigureAwait(false);
        var index = all.FindIndex(one => one.Id == id);
        if (index < 0)
        {
            return Missing(id);
        }

        var source = all[index];
        var target = targetId.HasValue ? all.FindIndex(one => one.Id == targetId.Value) : index + (up ? -1 : 1);
        if (targetId.HasValue && target < 0)
        {
            return Missing(targetId.Value);
        }

        var next = targetId.HasValue ? RowOrder.Destination(index, target, up) : target;
        if (next >= 0 && next < all.Count && next != index)
        {
            RowOrder.Place(all, index, next, one => one.Position, (one, position) => one.Position = position);
            await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return GeoResult.Done(Read(source));
    }, ct);

    /// <summary>
    /// Records what a download left on a source.
    /// </summary>
    public async Task<GeoResult> StampAsync(long id, GeoDownload download, CancellationToken ct)
    {
        var entity = await _db.GeoSources.FirstOrDefaultAsync(source => source.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        Stamp(entity, download);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        return GeoResult.Done(Read(entity));
    }

    /// <summary>
    /// Stores the file of the current source.
    /// </summary>
    public Task<GeoResult> SaveDownloadAsync(GeoSource expected, GeoFetched fetched, CancellationToken ct) => _db.AloneAsync(async () =>
    {
        var held = await _db.GeoSources.AsNoTracking().FirstOrDefaultAsync(one => one.Id == expected.Id, ct).ConfigureAwait(false);
        if (held is null)
        {
            return Missing(expected.Id);
        }

        if (held.Name != expected.Name || held.Url != expected.Url || held.Kind != expected.Kind || held.UpdatedUtc != expected.UpdatedUtc)
        {
            return GeoResult.No(GeoOutcome.Invalid, "source-changed", "the source changed while it was downloaded");
        }

        var entity = await _db.GeoSources.FirstAsync(one => one.Id == held.Id, ct).ConfigureAwait(false);
        if (fetched.Data is { } data)
        {
            await _files.WriteAsync(entity.Name, data, ct).ConfigureAwait(false);
        }

        Stamp(entity, fetched.Download);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);
        return GeoResult.Done(Read(entity));
    }, ct);

    private static void Stamp(GeoSourceEntity entity, GeoDownload download)
    {
        entity.UpdatedUtc = download.AtUtc;
        entity.Sha256 = download.Sha256;
        entity.EntryCount = download.EntryCount;
        entity.Size = download.Size;
        entity.ETag = download.ETag;
        entity.LastModified = download.LastModified;
        entity.LastError = string.Empty;
    }

    /// <summary>
    /// Records why a download of a source did not go through.
    /// </summary>
    public async Task<GeoResult> FailAsync(long id, string reason, CancellationToken ct)
    {
        var entity = await _db.GeoSources.FirstOrDefaultAsync(source => source.Id == id, ct).ConfigureAwait(false);
        if (entity is null)
        {
            return Missing(id);
        }

        entity.LastError = reason;
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        return GeoResult.Done(Read(entity));
    }

    private async Task<GeoResult?> CheckAsync(GeoSource draft, long id, CancellationToken ct)
    {
        if (GeoSourceRules.Check(draft) is { } fault)
        {
            return GeoResult.No(GeoOutcome.Invalid, fault.Code, fault.Message);
        }

        var name = draft.Name.Trim();
        if (await _db.GeoSources.AnyAsync(source => source.Name == name && source.Id != id, ct).ConfigureAwait(false))
        {
            return GeoResult.No(GeoOutcome.NameTaken, "name-taken", $"the panel already carries a source called '{name}'");
        }

        var url = draft.Url.Trim();
        if (await _db.GeoSources.AnyAsync(source => source.Url == url && source.Id != id, ct).ConfigureAwait(false))
        {
            return GeoResult.No(GeoOutcome.UrlTaken, "url-taken", $"the panel already downloads '{url}'");
        }

        return null;
    }

    private static GeoResult Missing(long id) =>
        GeoResult.No(GeoOutcome.Unknown, "unknown-source", $"there is no geo source under the number {id}");

    private GeoSourceEntity InsertStandard(List<GeoSourceEntity> held, GeoSource source, DateTimeOffset now)
    {
        var name = source.Name;
        for (var suffix = 2; held.Exists(one => one.Name == name); suffix++)
        {
            name = $"{source.Name}-{suffix}";
        }

        var entity = new GeoSourceEntity { CreatedUtc = now, Position = Place(held, source), DefaultKey = source.Name };
        Write(entity, source with { Name = name });
        foreach (var later in held.Where(one => one.Position >= entity.Position))
        {
            later.Position++;
        }

        held.Add(entity);
        held.Sort((one, other) => one.Position.CompareTo(other.Position));
        _db.GeoSources.Add(entity);

        return entity;
    }

    private static bool Same(GeoSourceEntity entity, GeoSource source) =>
        entity.DefaultKey == source.Name || SameUrl(entity, source);

    private static bool SameUrl(GeoSourceEntity entity, GeoSource source) =>
        string.Equals(entity.Url, source.Url, StringComparison.OrdinalIgnoreCase);

    // Returns the place of a standard source: in front of the first held one that follows it in the set, else last.
    private static int Place(List<GeoSourceEntity> held, GeoSource source)
    {
        var next = GeoDefaults.Sources
            .Where(other => other.Position > source.Position)
            .OrderBy(other => other.Position)
            .Select(other => held.Find(entity => Same(entity, other)))
            .FirstOrDefault(entity => entity is not null);

        return next?.Position ?? (held.Count == 0 ? 1 : held[^1].Position + 1);
    }

    private static void Forget(GeoSourceEntity entity)
    {
        entity.UpdatedUtc = null;
        entity.Sha256 = string.Empty;
        entity.EntryCount = 0;
        entity.Size = 0;
        entity.ETag = string.Empty;
        entity.LastModified = string.Empty;
        entity.LastError = string.Empty;
    }

    private static GeoSource Read(GeoSourceEntity entity) => new()
    {
        Id = entity.Id,
        Name = entity.Name,
        Kind = entity.Kind,
        Url = entity.Url,
        Position = entity.Position,
        IsEnabled = entity.IsEnabled,
        UpdatedUtc = entity.UpdatedUtc,
        Sha256 = entity.Sha256,
        EntryCount = entity.EntryCount,
        Size = entity.Size,
        ETag = entity.ETag,
        LastModified = entity.LastModified,
        LastError = entity.LastError,
    };

    private static void Write(GeoSourceEntity entity, GeoSource source)
    {
        entity.Name = source.Name.Trim();
        entity.Kind = source.Kind.ToLowerInvariant();
        entity.Url = source.Url.Trim();
        entity.IsEnabled = source.IsEnabled;
    }
}
