using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;
using System.Text;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed class ServerReleaseFeed
{
    private sealed record Offer(GitHubReleaseSource Source, FederationCatalogItem[] Items, IReadOnlyDictionary<string, string> Failed);

    private const string TagHeader = "X-AmneziaGeo-Release-Tag";
    private static readonly TimeSpan CatalogTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan TransferTimeout = TimeSpan.FromMinutes(30);
    private readonly ConcurrentDictionary<Guid, Offer> _offers = new();
    private readonly ILogger<ServerReleaseFeed> _logger;
    private readonly HttpClient _client;

    /// <summary>
    /// ctor
    /// </summary>
    public ServerReleaseFeed(
        HttpClient client,
        ILogger<ServerReleaseFeed>? logger = null)
    {
        _client = client;
        _logger = logger ?? NullLogger<ServerReleaseFeed>.Instance;
    }

    internal static string? Normalize(string? url)
    {
        var value = url?.Trim();
        if (value is not { Length: > 0 and <= ClientUpdateRules.MaxAddressLength }
            || !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || value.Any(c => c is '@' or '\\' or '%' or '?' or '#' || char.IsControl(c) || char.IsWhiteSpace(c))
            || value.Split('/').Any(segment => segment is "." or "..")
            || !Uri.TryCreate(value, UriKind.Absolute, out var address)
            || address is not { Scheme: "https", UserInfo.Length: 0, Port: > 0, Query.Length: 0, Fragment.Length: 0 }
            || FederationCatalogContract.Host(address.IdnHost) is not { } host
            || IPAddress.TryParse(host, out var ip) && ip.GetAddressBytes() is [169, 254, _, _]
            || host == "github.com" || host.EndsWith(".github.com", StringComparison.Ordinal)
            || address.AbsolutePath.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('/' or '-' or '_' or '.')))
        {
            return null;
        }

        return address.AbsoluteUri.TrimEnd('/');
    }

    internal bool Contains(Guid id) => _offers.ContainsKey(id);

    internal string[] FailedChannels(Guid id) =>
        _offers.TryGetValue(id, out var offer) ? [.. offer.Failed.Keys] : [];

    internal string? ChannelError(Guid id, string channel) =>
        _offers.TryGetValue(id, out var offer) ? offer.Failed.GetValueOrDefault(channel) : null;

    internal async Task<FederationReleaseSource> ReadAsync(GitHubReleaseSource source, CancellationToken ct)
    {
        var url = Normalize(source.Url);
        if (url is null || source.Kind != "server" || !source.Stable && !source.Beta
            || source.Token is { } token && (token.Length > 4096 || token.Any(c => c is < '!' or > '~')))
        {
            throw new InvalidDataException("Invalid update server source.");
        }

        var normalized = source with { Url = url };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CatalogTimeout);
        var items = new List<FederationCatalogItem>();
        var failed = new Dictionary<string, string>(StringComparer.Ordinal);
        var failure = default(ExceptionDispatchInfo);
        if (source.Stable)
        {
            await ReadChannelAsync(ReleaseChannel.Stable).ConfigureAwait(false);
        }

        if (source.Beta)
        {
            await ReadChannelAsync(ReleaseChannel.Beta).ConfigureAwait(false);
        }

        if (items.Count == 0)
        {
            failure?.Throw();
        }

        var id = Guid.NewGuid();
        _offers[id] = new Offer(normalized, [.. items], failed);
        return new FederationReleaseSource(id, [.. items]);

        async Task ReadChannelAsync(string channel)
        {
            try
            {
                var files = await InstallersAsync(normalized, channel, limit.Token).ConfigureAwait(false);
                items.AddRange(files);
            }
            catch (Exception ex) when (source.Stable && source.Beta && !limit.IsCancellationRequested
                && ex is InvalidDataException or IOException or HttpRequestException or OperationCanceledException)
            {
                var address = new Uri(url);
                _logger.LogWarning(ex, "Could not read the {Channel} catalog from {Server}", channel, address.Authority);
                failed[channel] = FederationReleaseSync.ErrorCode(ex);
                if (failure is null || ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden })
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                }
            }
        }
    }

    internal async Task DownloadAsync(
        Guid id,
        FederationCatalogItem item,
        Stream stream,
        CancellationToken ct)
    {
        if (!_offers.TryGetValue(id, out var offer) || !offer.Items.Contains(item))
        {
            throw new InvalidDataException("The update server did not offer this installer.");
        }

        var separator = item.Id.IndexOf(':', StringComparison.Ordinal);
        var name = item.Id[(separator + 1)..];
        var url = $"{offer.Source.Url}/{item.Channel}/{name}";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TransferTimeout);
        using var response = await GetAsync(url, offer.Source.Token, limit.Token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is { } length && length != item.Bytes)
        {
            throw new InvalidDataException("Unexpected installer length.");
        }

        var source = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        var verified = await FederationTransport.CopyVerifiedAsync(source, stream, item, limit.Token).ConfigureAwait(false);
        if (!verified)
        {
            throw new InvalidDataException("Installer verification failed.");
        }
    }

    private async Task<FederationCatalogItem[]> InstallersAsync(
        GitHubReleaseSource source,
        string channel,
        CancellationToken ct)
    {
        var url = $"{source.Url}/{channel}/{ReleaseManifest.FileName}";
        using var response = await GetAsync(url, source.Token, ct).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is > ReleaseManifest.MaxSize)
        {
            throw new InvalidDataException("The update server manifest is too large.");
        }

        await response.Content.LoadIntoBufferAsync(ReleaseManifest.MaxSize, ct).ConfigureAwait(false);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var json = Encoding.UTF8.GetString(bytes);
        var manifest = ReleaseManifest.Parse(json);
        if (manifest is not { Installers.Count: > 0 and <= FederationCatalogContract.MaxItems })
        {
            throw FederationReleaseSync.InvalidCatalog("manifest", "Invalid release manifest.");
        }

        var tag = ReadTag(response, manifest);
        if (channel == ReleaseChannel.Beta && tag.Channel == ReleaseChannel.Stable)
        {
            return [];
        }

        if (tag.Channel != channel)
        {
            throw FederationReleaseSync.InvalidCatalog("channel", "Unexpected update channel.");
        }

        var slots = ReleaseSlots.Of(tag.Version);
        var items = new List<FederationCatalogItem>();
        foreach (var file in manifest.Installers)
        {
            if (file is not { Name.Length: > 0 }
                || slots.FirstOrDefault(slot => slot.Name == file.Name) is not { IsPatch: false } slot
                || file.Platform != slot.Platform || file.Arch != slot.Arch || file.Variant != slot.Variant)
            {
                throw new InvalidDataException("Unexpected installer in the release manifest.");
            }

            var id = $"{tag}:{slot.Name}";
            var item = new FederationCatalogItem(id, Version: manifest.Version, Channel: channel,
                Platform: slot.Platform, Architecture: slot.Arch, Sha256: file.Sha256, Bytes: file.Size);
            items.Add(item);
        }

        var entries = items.ToArray();
        var catalog = new FederationCatalog("updates", true, entries);
        if (!FederationCatalogContract.Valid([catalog]))
        {
            throw new InvalidDataException("Invalid update server catalog.");
        }

        return entries;
    }

    private static ReleaseTag ReadTag(HttpResponseMessage response, ReleaseManifest manifest)
    {
        var text = manifest.Channel == ReleaseChannel.Beta ? $"v{manifest.Version}-beta.1" : $"v{manifest.Version}";
        if (response.Headers.TryGetValues(TagHeader, out var headers))
        {
            var values = headers.ToArray();
            if (values.Length != 1)
            {
                throw new InvalidDataException("Ambiguous release tag.");
            }

            text = values[0];
        }

        if (text.Length > 64 || text.Any(c => !char.IsAscii(c))
            || !ReleaseTag.TryParse(text, out var tag) || tag.ToString() != text
            || tag.Version.ToString() != manifest.Version || tag.Channel != manifest.Channel)
        {
            throw new InvalidDataException("The release tag does not match the manifest.");
        }

        return tag;
    }

    private async Task<HttpResponseMessage> GetAsync(
        string url,
        string? token,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("AmneziaGeo-Server");
        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            var status = response.StatusCode;
            response.Dispose();
            var message = $"Update server request failed (HTTP {(int)status}).";
            throw new HttpRequestException(message, null, status);
        }

        if (response.Content.Headers.ContentEncoding.Count != 0)
        {
            response.Dispose();
            throw new InvalidDataException("Invalid update server content encoding.");
        }

        return response;
    }
}
