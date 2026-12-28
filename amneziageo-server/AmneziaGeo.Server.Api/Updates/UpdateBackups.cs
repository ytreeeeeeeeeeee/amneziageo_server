using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AmneziaGeo.Server.Api.Updates;

internal sealed record StoredUpdateBackup(
    string Id,
    string Path,
    string? Identity,
    bool HasDatabase,
    DateTimeOffset CreatedAt,
    DateTimeOffset InstalledAt,
    string? From,
    string? To,
    long Bytes);

internal sealed record BackupTarget(string Version, string Artifact, string? ComposeTag = null);

internal static partial class UpdateBackups
{
    private const string MetadataName = "update.json";
    private const string Native = "native:releases/";
    private const string Docker = "docker:";
    private static readonly string[] DatabaseFiles = ["server.db", "server.db-wal", "server.db-shm", "server.db-journal"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<StoredUpdateBackup> List(string data)
    {
        var root = Root(data);
        if (!Plain(root))
        {
            return [];
        }

        return [.. root.EnumerateDirectories()
            .Select(backup => Find(data, backup.Name))
            .OfType<StoredUpdateBackup>()
            .OrderByDescending(backup => backup.CreatedAt)
            .ThenByDescending(backup => backup.Id, StringComparer.Ordinal)];
    }

    public static StoredUpdateBackup? Find(string data, string id)
    {
        if (!SnapshotId().IsMatch(id)
            || !DateTimeOffset.TryParseExact(id[..15], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var created))
        {
            return null;
        }

        var root = Root(data);
        var folder = new DirectoryInfo(Path.Combine(root.FullName, id));
        if (!Plain(root) || !Plain(folder))
        {
            return null;
        }

        var build = new FileInfo(Path.Combine(folder.FullName, "build"));
        var identity = Plain(build) && build.Length <= 256 ? File.ReadAllText(build.FullName).TrimEnd('\r', '\n') : null;
        var metadata = ReadMetadata(folder.FullName);
        var database = new FileInfo(Path.Combine(folder.FullName, "server.db"));
        var hasDatabase = Plain(database) && database.Length > 0 && DatabaseFiles.Skip(1)
            .Select(name => new FileInfo(Path.Combine(folder.FullName, name)))
            .All(file => file.LinkTarget is null && (!file.Exists || Plain(file)));
        var bytes = folder.EnumerateFiles().Where(Plain).Sum(file => file.Length);

        var installedAt = metadata?.InstalledAt ?? created;
        return new StoredUpdateBackup(id, folder.FullName, identity, hasDatabase, created,
            installedAt, metadata?.From, metadata?.To, bytes);
    }

    public static void MarkInstalled(string backup, string from, string to)
    {
        if (backup.Length == 0)
        {
            return;
        }

        var path = Path.Combine(backup, MetadataName);
        var stage = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(stage, JsonSerializer.Serialize(new Metadata(DateTimeOffset.UtcNow, from, to), Json));
            File.Move(stage, path, overwrite: true);
        }
        finally
        {
            File.Delete(stage);
        }
    }

    public static void Delete(StoredUpdateBackup backup)
    {
        Directory.Delete(backup.Path, recursive: true);
    }

    public static void DropBinding(string data, StoredUpdateBackup backup)
    {
        if (PackageRelease(backup) is null && DockerBuild(backup) is null)
        {
            return;
        }

        var root = new DirectoryInfo(Path.Combine(data, "rollback"));
        var binding = new FileInfo(Path.Combine(root.FullName, ReleaseDatabases.Key(backup.Identity!)));
        if (Plain(root) && Plain(binding) && binding.Length <= 512
            && File.ReadAllLines(binding.FullName) is [var identity, var path]
            && identity == backup.Identity && path == "backup/" + backup.Id)
        {
            binding.Delete();
        }
    }

    public static string? PackageRelease(StoredUpdateBackup backup) =>
        backup.Identity is { } identity && identity.StartsWith(Native, StringComparison.Ordinal)
            && ReleaseName().IsMatch(identity[Native.Length..])
            ? identity[Native.Length..] : null;

    public static string? PackageVersion(string baseDirectory, StoredUpdateBackup backup)
    {
        if (PackageRelease(backup) is not { } release)
        {
            return null;
        }

        var folder = Path.Combine(baseDirectory, "releases", release);
        var marker = new FileInfo(Path.Combine(folder, "version"));
        if (Plain(marker) && marker.Length <= 64 && VersionText(File.ReadAllText(marker.FullName).Trim()) is { } version)
        {
            return version;
        }

        var assembly = new FileInfo(Path.Combine(folder, "AmneziaGeo.Server.Api.dll"));
        if (!Plain(assembly))
        {
            return null;
        }

        try
        {
            return AssemblyName.GetAssemblyName(assembly.FullName).Version?.ToString(4);
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    public static bool CanRestorePackage(string baseDirectory, string data, StoredUpdateBackup backup)
    {
        if (!backup.HasDatabase || PackageRelease(backup) is not { } release)
        {
            return false;
        }

        var current = new DirectoryInfo(Path.Combine(baseDirectory, "current")).ResolveLinkTarget(returnFinalTarget: true);
        var releases = new DirectoryInfo(Path.Combine(baseDirectory, "releases"));
        var target = new DirectoryInfo(Path.Combine(releases.FullName, release));
        var binary = new FileInfo(Path.Combine(target.FullName, "AmneziaGeo.Server.Api"));
        var web = new DirectoryInfo(Path.Combine(baseDirectory, "web", release));
        var profiles = new DirectoryInfo(Path.Combine(data, "proxy-handover", "releases"));
        var profile = new DirectoryInfo(Path.Combine(profiles.FullName, release));
        return current is not null && current.FullName != target.FullName
            && Plain(releases) && Plain(target) && Executable(binary)
            && Plain(web.Parent!) && Plain(web) && Plain(new FileInfo(Path.Combine(web.FullName, "index.html")))
            && Plain(profiles.Parent!) && Plain(profiles) && Plain(profile)
            && Plain(new FileInfo(Path.Combine(profile.FullName, "panel.env")))
            && Plain(new FileInfo(Path.Combine(profile.FullName, "legacy")));
    }

    public static string? DockerBuild(StoredUpdateBackup backup) =>
        backup.Identity is { } identity && identity.StartsWith(Docker, StringComparison.Ordinal)
            && ImageId().IsMatch(identity[Docker.Length..])
            ? identity[Docker.Length..] : null;

    public static string? VersionText(string? value) =>
        Version.TryParse(value, out var version)
            ? new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision)).ToString()
            : null;

    private static DirectoryInfo Root(string data) => new(Path.Combine(data, "backup"));

    private static bool Executable(FileInfo file) => Plain(file) && (!OperatingSystem.IsLinux()
        || (File.GetUnixFileMode(file.FullName) & UnixFileMode.UserExecute) != 0);

    private static bool Plain(FileSystemInfo item) => item.Exists && (item.Attributes & FileAttributes.ReparsePoint) == 0;

    private static Metadata? ReadMetadata(string folder)
    {
        var file = new FileInfo(Path.Combine(folder, MetadataName));
        if (!Plain(file) || file.Length > 1024)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Metadata>(File.ReadAllText(file.FullName), Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Metadata(DateTimeOffset? InstalledAt, string? From, string? To);

    [GeneratedRegex(@"\A[0-9]{8}-[0-9]{6}-database\.[a-zA-Z0-9]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SnapshotId();

    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9._-]{0,127}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseName();

    [GeneratedRegex(@"\Asha256:[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImageId();
}
