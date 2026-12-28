using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Updates;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed class GitHubReleaseFeed
{
    private sealed record Release(
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("draft")] bool? Draft,
        [property: JsonPropertyName("prerelease")] bool? Prerelease,
        [property: JsonPropertyName("assets")] JsonElement Assets);

    private sealed record Asset(
        [property: JsonPropertyName("id")] long Id,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("state")] string? State,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("digest")] string? Digest);

    private sealed record Installer(FederationCatalogItem Item, string Url);

    private sealed record Catalog(EntityTagHeaderValue ETag, Installer[] Files);

    private sealed record Offer(GitHubReleaseSource Source, Installer[] Files, IReadOnlyDictionary<string, string> Failed);

    private const int PageSize = 100;
    private const int MaxPageBytes = 6 * 1024 * 1024;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(2);
    private static readonly TimeSpan CatalogTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan TransferTimeout = TimeSpan.FromMinutes(30);
    private readonly ConcurrentDictionary<Guid, Offer> _offers = new();
    private readonly ILogger<GitHubReleaseFeed> _logger;
    private readonly HttpClient _client;
    private readonly IMemoryCache _cache;

    /// <summary>
    /// ctor
    /// </summary>
    public GitHubReleaseFeed(
        HttpClient client,
        IMemoryCache cache,
        ILogger<GitHubReleaseFeed>? logger = null)
    {
        _client = client;
        _cache = cache;
        _logger = logger ?? NullLogger<GitHubReleaseFeed>.Instance;
    }

    internal async Task<FederationReleaseSource> ReadAsync(GitHubReleaseSource source, CancellationToken ct)
    {
        var url = GitHubReleaseSource.Normalize(source.Url);
        if (url is null || source.Kind != "github" || !source.Stable && !source.Beta
            || source.Token is { } token && (token.Length > 4096 || token.Any(c => c is < '!' or > '~')))
        {
            throw new InvalidDataException("Invalid GitHub release source.");
        }

        var normalized = source with { Url = url };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CatalogTimeout);
        var failed = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = await CatalogAsync(normalized, failed, limit.Token).ConfigureAwait(false);
        var id = Guid.NewGuid();
        _offers[id] = new Offer(normalized, files, failed);
        var items = files.Select(file => file.Item).ToArray();
        return new FederationReleaseSource(id, items);
    }

    internal string[] FailedChannels(Guid id) =>
        _offers.TryGetValue(id, out var offer) ? [.. offer.Failed.Keys] : [];

    internal string? ChannelError(Guid id, string channel) =>
        _offers.TryGetValue(id, out var offer) ? offer.Failed.GetValueOrDefault(channel) : null;

    internal async Task DownloadAsync(
        Guid id,
        FederationCatalogItem item,
        Stream stream,
        CancellationToken ct)
    {
        if (!_offers.TryGetValue(id, out var offer) || offer.Files.FirstOrDefault(file => file.Item == item) is not { } selected)
        {
            throw new InvalidDataException("The selected repository did not offer this installer.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TransferTimeout);
        await TransferAsync(selected, offer.Source.Token, stream, limit.Token).ConfigureAwait(false);
    }

    private async Task<Installer[]> CatalogAsync(
        GitHubReleaseSource source,
        Dictionary<string, string> failed,
        CancellationToken ct)
    {
        var repository = source.Url[GitHubReleaseSource.Prefix.Length..];
        var api = $"https://api.github.com/repos/{repository}/releases";
        var endpoint = $"{api}?per_page={PageSize}";
        var credential = TokenKey(source.Token);
        var key = (repository, source.Stable, source.Beta, credential);
        var cached = _cache.Get<Catalog>(key);
        using var response = await GetAsync(endpoint, cached?.ETag, ct, source.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
        {
            return cached.Files;
        }

        _cache.Remove(key);
        var chosen = new Dictionary<string, (ReleaseTag Tag, Release Release)>();
        var count = await SelectAsync(response).ConfigureAwait(false);
        var incomplete = source.Stable && !chosen.ContainsKey(ReleaseChannel.Stable)
            || source.Beta && !chosen.ContainsKey(ReleaseChannel.Beta);
        var next = count == PageSize && incomplete;
        if (next)
        {
            var secondPage = endpoint + "&page=2";
            using var more = await GetAsync(secondPage, null, ct, source.Token).ConfigureAwait(false);
            await SelectAsync(more).ConfigureAwait(false);
        }

        var items = new List<Installer>();
        foreach (var (tag, release) in chosen.Values)
        {
            try
            {
                var prefix = source.HasToken ? $"{api}/assets/" : $"{source.Url}/releases/download/{tag}/";
                var files = await InstallersAsync(prefix, tag, release, source.Token, credential, ct).ConfigureAwait(false);
                items.AddRange(files);
            }
            catch (Exception ex) when (chosen.Count > 1 && !ct.IsCancellationRequested
                && ex is InvalidDataException or IOException or JsonException or HttpRequestException or OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not read release {Tag} from GitHub repository {Repository}", tag, repository);
                failed[tag.Channel] = FederationReleaseSync.ErrorCode(ex);
                if (failed.Count == chosen.Count)
                {
                    throw;
                }
            }
        }

        var result = items.ToArray();
        var entries = result.Select(file => file.Item).ToArray();
        var catalog = new FederationCatalog("updates", true, entries);
        if (result.Length == 0 || !FederationCatalogContract.Valid([catalog]))
        {
            throw FederationReleaseSync.InvalidCatalog("no-releases", "No valid release catalog for the selected GitHub channels.");
        }

        if (!incomplete && failed.Count == 0 && response.Headers.ETag is { } etag)
        {
            var entry = new Catalog(etag, result);
            _cache.Set(key, entry, CacheLifetime);
        }

        return result;

        async Task<int> SelectAsync(HttpResponseMessage page)
        {
            RequireSuccess(page);
            await page.Content.LoadIntoBufferAsync(MaxPageBytes, ct).ConfigureAwait(false);
            var data = await page.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            var releases = JsonSerializer.Deserialize<Release?[]>(data);
            if (releases is null || releases.Length > PageSize)
            {
                throw new InvalidDataException("Invalid GitHub releases page.");
            }

            foreach (var release in releases)
            {
                if (release is not { Draft: false } || !ReleaseTag.TryParse(release.Tag, out var tag)
                    || tag.ToString() != release.Tag
                    || !(tag.Channel == ReleaseChannel.Stable && source.Stable && release.Prerelease == false
                        || tag.Channel == ReleaseChannel.Beta && source.Beta && release.Prerelease == true))
                {
                    continue;
                }

                if (!chosen.TryGetValue(tag.Channel, out var previous) || tag.CompareTo(previous.Tag) > 0)
                {
                    chosen[tag.Channel] = (tag, release);
                }
            }

            return releases.Length;
        }
    }

    private static string? TokenKey(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        var bytes = Encoding.UTF8.GetBytes(token);
        var digest = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(digest);
    }

    private async Task<Installer[]> InstallersAsync(
        string prefix,
        ReleaseTag tag,
        Release release,
        string? token,
        string? credential,
        CancellationToken ct)
    {
        if (release.Assets.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Missing GitHub asset list.");
        }

        var assets = new Dictionary<string, Asset>(StringComparer.Ordinal);
        foreach (var entry in release.Assets.EnumerateArray())
        {
            var asset = entry.Deserialize<Asset>();
            if (asset is not { Name.Length: > 0 } || !assets.TryAdd(asset.Name, asset))
            {
                throw new InvalidDataException("Invalid GitHub asset list.");
            }
        }

        var descriptor = AssetItem(ReleaseManifest.FileName);
        if (descriptor.Item.Bytes > ReleaseManifest.MaxSize)
        {
            throw new InvalidDataException("The GitHub release manifest is too large.");
        }

        var key = (descriptor.Url, descriptor.Item.Bytes, descriptor.Item.Sha256, credential);
        if (!_cache.TryGetValue<ReleaseManifest>(key, out var manifest))
        {
            using var buffer = new MemoryStream();
            await TransferAsync(descriptor, token, buffer, ct).ConfigureAwait(false);
            var bytes = buffer.ToArray();
            var json = Encoding.UTF8.GetString(bytes);
            manifest = ReleaseManifest.Parse(json);
        }

        var version = tag.Version.ToString();
        if (manifest is null)
        {
            throw FederationReleaseSync.InvalidCatalog("manifest", "Invalid GitHub update.json.");
        }

        if (manifest.Installers.Count == 0)
        {
            throw FederationReleaseSync.InvalidCatalog("no-installers", "No client installers in update.json.");
        }

        if (manifest.Version != version)
        {
            throw FederationReleaseSync.InvalidCatalog("version", "The release version differs from the tag.");
        }

        if (manifest.Channel != tag.Channel)
        {
            throw FederationReleaseSync.InvalidCatalog("channel", "The release channel differs from the tag.");
        }

        var items = new List<Installer>();
        var slots = ReleaseSlots.Of(tag.Version);
        foreach (var file in manifest.Installers)
        {
            if (file is not { Name.Length: > 0 } || slots.FirstOrDefault(c => c.Name == file.Name) is not { IsPatch: false } slot
                || file.Platform != slot.Platform || file.Arch != slot.Arch || file.Variant != slot.Variant)
            {
                throw new InvalidDataException("Invalid installer in the GitHub release manifest.");
            }

            var selected = AssetItem(slot.Name);
            var item = selected.Item;
            if (file.Size != item.Bytes || !string.Equals(file.Sha256, item.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw FederationReleaseSync.InvalidCatalog("metadata", "GitHub asset metadata does not match the release manifest.");
            }

            var installer = item with { Version = version, Channel = tag.Channel, Platform = slot.Platform, Architecture = slot.Arch };
            var fileOffer = selected with { Item = installer };
            items.Add(fileOffer);
        }

        _cache.Set(key, manifest, CacheLifetime);
        return [.. items];

        Installer AssetItem(string name)
        {
            if (!assets.Remove(name, out var asset) || asset.State != "uploaded"
                || !FederationCatalogContract.FileBytes(asset.Size)
                || asset.Digest is null || !asset.Digest.StartsWith("sha256:", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Missing GitHub release asset or digest.");
            }

            var digest = asset.Digest[7..];
            if (!FederationCatalogContract.FileDigest(digest))
            {
                throw new InvalidDataException("Invalid GitHub release digest.");
            }

            if (credential is not null && asset.Id <= 0)
            {
                throw new InvalidDataException("Missing GitHub release asset id.");
            }

            var url = credential is null ? prefix + name : $"{prefix}{asset.Id}";
            var id = $"{tag}:{name}";
            var item = new FederationCatalogItem(id, Sha256: digest, Bytes: asset.Size);
            return new Installer(item, url);
        }
    }

    private async Task TransferAsync(
        Installer file,
        string? token,
        Stream destination,
        CancellationToken ct)
    {
        var item = file.Item;
        using var response = await GetAsync(file.Url, null, ct, token, asset: true).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect)
        {
            if (response.Headers.Location is not
                {
                    IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0,
                    Host: "release-assets.githubusercontent.com" or "objects.githubusercontent.com",
                } location)
            {
                throw new InvalidDataException("Invalid GitHub release redirect.");
            }

            using var download = await GetAsync(location.AbsoluteUri, null, ct).ConfigureAwait(false);
            await CopyAsync(download).ConfigureAwait(false);
            return;
        }

        await CopyAsync(response).ConfigureAwait(false);

        async Task CopyAsync(HttpResponseMessage result)
        {
            RequireSuccess(result);
            if (result.Content.Headers.ContentLength is { } length && length != item.Bytes)
            {
                throw new InvalidDataException("Unexpected GitHub asset length.");
            }

            var stream = await result.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            if (!await FederationTransport.CopyVerifiedAsync(stream, destination, item, ct).ConfigureAwait(false))
            {
                throw FederationReleaseSync.InvalidCatalog("integrity", "The GitHub release asset failed verification.");
            }
        }
    }

    private async Task<HttpResponseMessage> GetAsync(
        string url,
        EntityTagHeaderValue? etag,
        CancellationToken ct,
        string? token = null,
        bool asset = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("AmneziaGeo-Server");
        if (!string.IsNullOrEmpty(token))
        {
            if (request.RequestUri is not { Scheme: "https", Host: "api.github.com", IsDefaultPort: true, UserInfo.Length: 0 })
            {
                throw new InvalidDataException("Invalid GitHub API endpoint.");
            }

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var mediaType = asset ? "application/octet-stream" : "application/vnd.github+json";
            var accept = new MediaTypeWithQualityHeaderValue(mediaType);
            request.Headers.Accept.Add(accept);
        }

        if (etag is not null)
        {
            request.Headers.IfNoneMatch.Add(etag);
        }

        return await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
    }

    private static void RequireSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            var status = response.StatusCode;
            var message = $"GitHub request failed (HTTP {(int)status}).";
            throw new HttpRequestException(message, null, status);
        }

        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentEncoding.Count > 0)
        {
            throw new InvalidDataException("Unexpected GitHub response.");
        }
    }
}
