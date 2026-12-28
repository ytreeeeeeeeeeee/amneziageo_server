using System.Text;
using AmneziaGeo.Server.Updates;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record FederationUpdateComparison(
    string Channel, string Platform, string Architecture, string Variant, string? LocalTag, string RemoteTag, string Status);

internal static class FederationUpdateCatalog
{
    private const int ReleasesPerChannel = 8;

    internal static FederationCatalogItem[] ReadReleases(
        ReleaseStore store,
        CancellationToken ct,
        bool forExchange = true,
        ReleaseTag? minimum = null)
    {
        var directory = Path.Combine(store.Directory, ReleaseStore.Folder);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var tags = Directory.EnumerateDirectories(directory)
            .Select(path => ReleaseTag.TryParse(Path.GetFileName(path), out var tag) ? tag : null)
            .OfType<ReleaseTag>()
            .Where(tag => minimum is null || (tag.Channel == minimum.Channel && tag.CompareTo(minimum) >= 0))
            .Distinct()
            .OrderDescending()
            .ToArray();
        var channels = ReleaseChannel.All.Where(channel => minimum is null || channel == minimum.Channel)
            .Select(channel => ReadChannel(store, ForChannel(channel), ct)).ToArray();
        if (!forExchange)
        {
            return [.. channels.SelectMany(items => items)];
        }

        var selected = channels.SelectMany(items => PrioritizePlatforms(items).Select((item, index) => (item, index)))
            .OrderBy(entry => entry.index)
            .Take(FederationCatalogContract.MaxItems)
            .Select(entry => entry.item)
            .ToHashSet();
        return [.. channels.SelectMany(items => items).Where(selected.Contains)];

        IEnumerable<ReleaseTag> ForChannel(string channel)
        {
            var candidates = tags.Where(tag => tag.Channel == channel);
            return forExchange ? candidates.Take(ReleasesPerChannel) : candidates;
        }
    }

    internal static FederationUpdateComparison[] Compare(
        IEnumerable<FederationCatalogItem> local, IEnumerable<FederationCatalogItem> remote)
    {
        var installed = local.Select(InstallerOf).OfType<Installer>()
            .GroupBy(item => item.Key)
            .ToDictionary(group => group.Key, group => group.MaxBy(item => item.Tag)!);
        return [.. remote.Select(InstallerOf).OfType<Installer>().Select(CompareOne)];

        FederationUpdateComparison CompareOne(Installer offered)
        {
            var current = installed.GetValueOrDefault(offered.Key);
            var (channel, platform, architecture, variant) = offered.Key;
            return new FederationUpdateComparison(channel, platform, architecture, variant, current?.Tag.ToString(),
                offered.Tag.ToString(), CompareVersion(current, offered));
        }
    }

    internal static string CompareVersion(Installer? current, Installer offered)
    {
        if (current is null)
        {
            return "missing";
        }

        var order = offered.Tag.CompareTo(current.Tag);
        return order switch
        {
            > 0 => "newer",
            < 0 => "older",
            _ => current.Item.Bytes == offered.Item.Bytes
                && string.Equals(current.Item.Sha256, offered.Item.Sha256, StringComparison.OrdinalIgnoreCase) ? "same" : "conflict",
        };
    }

    internal static Installer? InstallerOf(FederationCatalogItem item)
    {
        var separator = item.Id.IndexOf(':', StringComparison.Ordinal);
        return separator > 0 && ReleaseTag.TryParse(item.Id[..separator], out var tag)
            && ReleaseSlots.Find(tag.Version, item.Id[(separator + 1)..]) is { IsPatch: false } slot
                ? new Installer(tag, slot, item) : null;
    }

    internal sealed record Installer(ReleaseTag Tag, ReleaseSlot Slot, FederationCatalogItem Item)
    {
        internal (string Channel, string Platform, string Architecture, string Variant) Key =>
            (Tag.Channel, Slot.Platform, Slot.Arch, Slot.Variant);
    }

    private static IEnumerable<FederationCatalogItem> PrioritizePlatforms(FederationCatalogItem[] items)
    {
        var primary = items.DistinctBy(item => (item.Platform, item.Architecture)).ToArray();
        return primary.Concat(items.Except(primary));
    }

    private static FederationCatalogItem[] ReadChannel(ReleaseStore store, IEnumerable<ReleaseTag> tags, CancellationToken ct)
    {
        var result = new List<FederationCatalogItem>();
        var slots = new HashSet<(string Platform, string Architecture, string Variant)>();
        foreach (var tag in tags)
        {
            ct.ThrowIfCancellationRequested();
            var name = tag.ToString();
            if (store.ResolveIn(name, ReleaseManifest.FileName) is not { } path || ReadManifest(path) is not { } manifest
                || manifest.Channel != tag.Channel || manifest.Version != tag.Version.ToString())
            {
                continue;
            }

            var directory = Path.GetDirectoryName(path)!;
            foreach (var installer in manifest.Installers)
            {
                if (installer is null || ReleaseSlots.Find(tag.Version, installer.Name) is not { IsPatch: false } slot
                    || slot.Platform != installer.Platform || slot.Arch != installer.Arch || slot.Variant != installer.Variant
                    || !FederationCatalogContract.FileDigest(installer.Sha256) || !FederationCatalogContract.FileBytes(installer.Size))
                {
                    continue;
                }

                var artifact = new FileInfo(Path.Combine(directory, slot.Name));
                if (artifact.Exists && artifact.Length == installer.Size && slots.Add((slot.Platform, slot.Arch, slot.Variant)))
                {
                    result.Add(new FederationCatalogItem(name + ":" + slot.Name, Version: manifest.Version, Channel: tag.Channel,
                        Platform: slot.Platform, Architecture: slot.Arch, Sha256: installer.Sha256, Bytes: installer.Size));
                }
            }
        }

        return [.. result];
    }

    private static ReleaseManifest? ReadManifest(string path)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length is <= 0 or > ReleaseManifest.MaxSize)
        {
            return null;
        }

        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return ReleaseManifest.Parse(Encoding.UTF8.GetString(bytes));
    }
}
