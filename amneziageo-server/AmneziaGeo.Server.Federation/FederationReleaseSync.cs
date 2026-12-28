using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Updates;
using static AmneziaGeo.Server.Api.Federation.FederationUpdateCatalog;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record FederationReleaseSource(Guid ServerId, FederationCatalogItem[] Items);

internal sealed record FederationReleaseResult(
    int Downloaded,
    int Skipped,
    int Conflicts,
    int Failed,
    string[] ConflictIds,
    string[] FailedIds)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }
}

internal static class FederationReleaseSync
{
    private const string StagePrefix = ".federation-stage-";

    private sealed record Offer(Installer Installer, Dictionary<Guid, FederationCatalogItem> Mirrors, string Status)
    {
        internal FederationCatalogItem Item => Installer.Item;
        internal bool Needed => Status is "newer" or "missing";
    }

    private static readonly object FailureKey = new();

    internal static InvalidDataException InvalidCatalog(string code, string message)
    {
        var error = new InvalidDataException(message);
        error.Data[FailureKey] = code;
        return error;
    }

    internal static string ErrorCode(Exception error) => error switch
    {
        InvalidDataException when error.Data[FailureKey] is string code => code,
        HttpRequestException { StatusCode: { } status } => $"http-{(int)status}",
        HttpRequestException => "unavailable",
        TimeoutException or OperationCanceledException => "timeout",
        InvalidDataException or JsonException => "invalid",
        ReleaseRefused { Code: "release-conflict" } => "conflict",
        _ => "download",
    };

    internal static async Task<FederationReleaseResult> RunAsync(
        ReleaseStore store,
        Func<CancellationToken, Task<FederationReleaseSource[]>> catalogs,
        Func<Guid, FederationCatalogItem, Stream, CancellationToken, Task> download,
        ILogger logger,
        CancellationToken ct,
        Action<Guid, FederationReleaseResult>? report = null)
    {
        var root = Path.Combine(store.Directory, ReleaseStore.Folder);
        if (Directory.CreateDirectory(root).LinkTarget is not null)
        {
            throw new IOException("The release folder cannot be a symbolic link");
        }

        using var lease = await AcquireAsync(root, logger, ct).ConfigureAwait(false);
        foreach (var abandoned in Directory.EnumerateDirectories(root, StagePrefix + "*"))
        {
            if (Guid.TryParseExact(Path.GetFileName(abandoned)[StagePrefix.Length..], "N", out _))
            {
                ClearStage(abandoned, logger);
            }
        }

        var initial = await catalogs(ct).ConfigureAwait(false);
        var offers = Plan(store, initial, ct);
        var published = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var errors = new Dictionary<(Guid Source, string Id), string>();
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        var failed = new List<string>();
        var downloaded = 0;
        foreach (var release in offers.GroupBy(offer => offer.Installer.Tag).OrderByDescending(group => group.Key))
        {
            var pending = release.Where(offer => offer.Needed).ToArray();
            if (HasConflict(release) || pending.Length == 0)
            {
                continue;
            }

            var stage = Path.Combine(root, StagePrefix + Guid.NewGuid().ToString("N"));
            var id = pending[0].Item.Id;
            try
            {
                var files = new List<ReleaseFileInfo>();
                var used = new Dictionary<string, Guid>(StringComparer.Ordinal);
                var tag = release.Key;
                if (new DirectoryInfo(Path.Combine(root, tag.ToString())).LinkTarget is not null)
                {
                    throw new IOException("The release tag cannot be a symbolic link");
                }

                Directory.CreateDirectory(stage);
                foreach (var target in pending)
                {
                    id = target.Item.Id;
                    if (await CurrentAsync().ConfigureAwait(false) is not { } offer)
                    {
                        break;
                    }

                    var name = offer.Installer.Slot.Name;
                    var orphan = Path.Combine(root, tag.ToString(), name);
                    if (File.Exists(orphan))
                    {
                        await VerifyAsync(offer, orphan, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        var path = Path.Combine(stage, name);
                        var disk = new DriveInfo(stage);
                        if (disk.IsReady && disk.AvailableFreeSpace < offer.Item.Bytes!.Value)
                        {
                            throw new IOException("Not enough disk space for the installer");
                        }

                        if (await TransferAsync(offer, path, CurrentAsync, download, errors, logger, ct).ConfigureAwait(false) is not { } peer)
                        {
                            break;
                        }

                        used.Add(id, peer);
                    }

                    files.Add(new ReleaseFileInfo(name, offer.Item.Bytes!.Value, offer.Item.Sha256!, string.Empty));
                }

                if (files.Count == pending.Length)
                {
                    var latest = await catalogs(ct).ConfigureAwait(false);
                    if (await store.PublishMirrorAsync(tag, stage, files,
                        () => StillNeeded(Plan(store, latest, ct, tag)), ct).ConfigureAwait(false))
                    {
                        downloaded += used.Count;
                        foreach (var (file, peer) in used)
                        {
                            published[file] = peer;
                        }

                        logger.LogInformation("Published {Count} synchronized files for {Tag}", files.Count, tag);
                    }
                }

                async Task<Offer?> CurrentAsync()
                {
                    var live = await catalogs(ct).ConfigureAwait(false);
                    var current = Plan(store, live, ct, tag);
                    return StillNeeded(current) ? current.Single(candidate => candidate.Item.Id == id) : null;
                }

                bool StillNeeded(Offer[] current)
                {
                    var sameTag = current.Where(offer => offer.Installer.Tag == tag).ToArray();
                    return !HasConflict(sameTag) && sameTag.Count(offer => offer.Needed) == pending.Length
                        && pending.All(expected => sameTag.Any(now => now.Needed && SameFile(expected.Item, now.Item)
                            && (!used.TryGetValue(now.Item.Id, out var peer) || now.Mirrors.ContainsKey(peer))));
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ReleaseRefused)
            {
                logger.LogWarning(ex, "Release synchronization failed for {FileId}", id);
                if (ex is ReleaseRefused { Code: "release-conflict" })
                {
                    conflicts.Add(id);
                }
                else
                {
                    failed.Add(id);
                }
            }
            finally
            {
                ClearStage(stage, logger);
            }
        }

        if (report is not null)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var source in initial.GroupBy(entry => entry.ServerId))
            {
                var result = SourceResult(source);
                report(source.Key, result);
            }
        }

        var skipped = offers.Count(offer => !conflicts.Contains(offer.Item.Id)) - downloaded - failed.Count;
        return new FederationReleaseResult(downloaded, skipped, conflicts.Count, failed.Count, [.. conflicts], [.. failed]);

        FederationReleaseResult SourceResult(IGrouping<Guid, FederationReleaseSource> source)
        {
            var rejected = new List<string>();
            var mismatched = new List<string>();
            var reason = default(string);
            var received = 0;
            var unchanged = 0;
            var ids = source.Where(ValidSource).SelectMany(entry => entry.Items)
                .Select(item => item.Id).Distinct(StringComparer.Ordinal);
            foreach (var file in ids)
            {
                if (conflicts.Contains(file))
                {
                    mismatched.Add(file);
                }
                else if (errors.TryGetValue((source.Key, file), out var code))
                {
                    rejected.Add(file);
                    reason ??= code;
                }
                else if (published.TryGetValue(file, out var from) && from == source.Key)
                {
                    received++;
                }
                else if (failed.Contains(file) && !errors.Keys.Any(key => key.Id == file))
                {
                    rejected.Add(file);
                    reason ??= "download";
                }
                else
                {
                    unchanged++;
                }
            }

            if (mismatched.Count > 0)
            {
                reason ??= "conflict";
            }

            return new FederationReleaseResult(received, unchanged, mismatched.Count, rejected.Count, [.. mismatched], [.. rejected])
            {
                Error = reason,
            };
        }

        bool HasConflict(IEnumerable<Offer> candidates)
        {
            var ids = candidates.Where(offer => offer.Status == "conflict").Select(offer => offer.Item.Id).ToArray();
            conflicts.UnionWith(ids);
            return ids.Length > 0;
        }
    }

    private static bool ValidSource(FederationReleaseSource source)
    {
        var catalog = new FederationCatalog("updates", true, source.Items);
        return FederationCatalogContract.Valid([catalog]);
    }

    private static Offer[] Plan(
        ReleaseStore store,
        FederationReleaseSource[] sources,
        CancellationToken ct,
        ReleaseTag? checking = null)
    {
        var installed = ReadReleases(store, ct, forExchange: false, minimum: checking).Select(InstallerOf).OfType<Installer>()
            .ToDictionary(item => item.Key);
        var groups = sources
            .Where(ValidSource)
            .SelectMany(source => source.Items.Select(InstallerOf).OfType<Installer>()
                .Where(item => (checking is null || item.Tag.Channel == checking.Channel)
                    && ReleaseSlots.Of(item.Tag.Version).Contains(item.Slot))
                .Select(item => (source.ServerId, File: item)))
            .GroupBy(entry => entry.File.Key);
        var result = new List<Offer>();
        foreach (var group in groups)
        {
            var newest = group.MaxBy(entry => entry.File.Tag).File;
            var latest = group.Where(entry => entry.File.Tag == newest.Tag).ToArray();
            var status = CompareVersion(installed.GetValueOrDefault(group.Key), newest);
            if (status != "older" && latest.Any(entry => !SameFile(entry.File.Item, newest.Item)))
            {
                status = "conflict";
            }

            var mirrors = latest.DistinctBy(entry => entry.ServerId).ToDictionary(entry => entry.ServerId, entry => entry.File.Item);
            result.Add(new Offer(newest, mirrors, status));
        }

        return [.. result];
    }

    private static bool SameFile(FederationCatalogItem first, FederationCatalogItem second) =>
        first.Id == second.Id && first.Bytes == second.Bytes
        && string.Equals(first.Sha256, second.Sha256, StringComparison.OrdinalIgnoreCase);

    private static async Task<Guid?> TransferAsync(
        Offer offer,
        string path,
        Func<Task<Offer?>> refresh,
        Func<Guid, FederationCatalogItem, Stream, CancellationToken, Task> download,
        Dictionary<(Guid Source, string Id), string> errors,
        ILogger logger,
        CancellationToken ct)
    {
        var current = offer;
        foreach (var peer in offer.Mirrors.Keys)
        {
            ct.ThrowIfCancellationRequested();
            current ??= await refresh().ConfigureAwait(false);
            if (current is null)
            {
                return null;
            }

            if (!current.Mirrors.TryGetValue(peer, out var item))
            {
                continue;
            }

            try
            {
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    await download(peer, item, stream, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                }

                await VerifyAsync(offer, path, ct).ConfigureAwait(false);
                return peer;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException
                || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                errors[(peer, offer.Item.Id)] = ErrorCode(ex);
                logger.LogWarning(ex, "Could not synchronize {FileId} from {PeerId}", offer.Item.Id, peer);
                File.Delete(path);
                current = null;
            }
        }

        throw new IOException("No mirror returned a verified installer");
    }

    private static async Task VerifyAsync(Offer offer, string path, CancellationToken ct)
    {
        if (new FileInfo(path).LinkTarget is not null)
        {
            throw new InvalidDataException("A release file cannot be a symbolic link");
        }

        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        if (file.Length != offer.Item.Bytes ||
            !Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false))
                .Equals(offer.Item.Sha256, StringComparison.OrdinalIgnoreCase) ||
            FileInspector.Check(offer.Installer.Slot, path) is not null)
        {
            throw new InvalidDataException("Installer does not match the advertised file");
        }
    }

    private static async Task<FileStream> AcquireAsync(string root, ILogger logger, CancellationToken ct)
    {
        var path = Path.Combine(root, ".federation-sync.lock");
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 11 or 32 or 33)
            {
                logger.LogTrace(ex, "Waiting for release synchronization");
                await Task.Delay(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
            }
        }
    }

    private static void ClearStage(string stage, ILogger logger)
    {
        try
        {
            if (Directory.Exists(stage) && !File.GetAttributes(stage).HasFlag(FileAttributes.ReparsePoint))
            {
                foreach (var file in Directory.EnumerateFiles(stage))
                {
                    File.Delete(file);
                }

                Directory.Delete(stage);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remove interrupted release staging directory {Stage}", stage);
        }
    }
}
