namespace AmneziaGeo.Server.Api.Federation;

internal sealed record ReleasePreset(GitHubReleaseSource Source, bool Automatic)
{
    internal static ReleasePreset Read(string? directory)
    {
        if (!string.IsNullOrEmpty(directory))
        {
            var file = Path.Combine(directory, "github-defaults");
            if (File.Exists(file))
            {
                var values = File.ReadAllLines(file);
                if (values is not [var address, "stable" or "beta" or "both", "auto" or "manual"] ||
                    GitHubReleaseSource.Normalize(address) is not { } url)
                {
                    throw new InvalidDataException("Invalid GitHub defaults");
                }

                var stable = values[1] != "beta";
                var beta = values[1] != "stable";
                var automatic = values[2] == "auto";
                var configured = new GitHubReleaseSource(url, stable, beta);
                return new ReleasePreset(configured, automatic);
            }
        }

        var source = new GitHubReleaseSource(ReleaseSyncConfiguration.Official, true, false);
        return new ReleasePreset(source, true);
    }
}
