namespace AmneziaGeo.Server.Updates;

public sealed partial class ReleaseStore
{
    internal async Task<bool> PublishMirrorAsync(
        ReleaseTag tag, string stage, IReadOnlyList<ReleaseFileInfo> files, Func<bool> stillNeeded, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (files.Count == 0 || !stillNeeded())
            {
                return false;
            }

            var home = Home(tag);
            var exists = System.IO.Directory.Exists(home);
            var now = _time.GetUtcNow();
            var release = exists ? Load(tag) : new Release(tag, new Record(string.Empty, now, now, []));
            foreach (var file in files)
            {
                var slot = Slot(tag, file.Name);
                var held = release.Record.Files.FirstOrDefault(entry => entry.Name == slot.Name);
                if (held is not null && (file.Size != held.Size ||
                    !file.Sha256.Equals(held.Sha256, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ReleaseRefused("release-conflict", $"the release holds another {slot.Name}", 409);
                }

                if (!File.Exists(Path.Combine(stage, slot.Name)))
                {
                    var path = Path.Combine(home, slot.Name);
                    if (!File.Exists(path) || !Digest(path).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ReleaseRefused("release-conflict", $"the release file changed: {slot.Name}", 409);
                    }
                }

                if (held is null)
                {
                    release.Record.Files.Add(file);
                }
            }

            Save(Touched(release), stage);
            ct.ThrowIfCancellationRequested();
            if (!exists)
            {
                System.IO.Directory.Move(stage, home);
                return true;
            }

            foreach (var file in files)
            {
                var name = file.Name;
                if (File.Exists(Path.Combine(stage, name)))
                {
                    File.Move(Path.Combine(stage, name), Path.Combine(home, name));
                }
            }

            File.Move(Path.Combine(stage, RecordName), Path.Combine(home, RecordName), overwrite: true);
            File.Move(Path.Combine(stage, ReleaseManifest.FileName), Path.Combine(home, ReleaseManifest.FileName), overwrite: true);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }
}
