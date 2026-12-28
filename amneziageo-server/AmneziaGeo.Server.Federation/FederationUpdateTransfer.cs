using System.Net.Http.Json;
using System.Text.Json.Serialization;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Updates;

namespace AmneziaGeo.Server.Api.Federation;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record FederationUpdateRequest(int TransferVersion, Guid SenderId, Guid RecipientId, string LinkId,
    DateTimeOffset SentAt, string Nonce, FederationCatalogItem Item);

internal sealed class FederationUpdateTransfer(
    FederationStore store, FederationSync sync, IFederationAvailability availability, IFederationCatalogSource catalogs,
    Func<ReleaseStore?> releases, FederationSignatures signatures, IFederationTransport transport, TimeProvider time,
    ILogger<FederationUpdateTransfer> logger)
{
    private static readonly Dictionary<(Guid Sender, string Nonce), DateTimeOffset> Requests = [];

    internal async Task<bool> CanReceiveAsync(Guid peerId, FederationCatalogItem item, CancellationToken ct) =>
        await OfferAsync(peerId, item, ct).ConfigureAwait(false) is not null;

    internal async Task<bool> DownloadAsync(Guid peerId, FederationCatalogItem item, Stream destination, CancellationToken ct)
    {
        if (await OfferAsync(peerId, item, ct).ConfigureAwait(false) is not { } offer)
        {
            return false;
        }

        using var request = await RequestAsync(offer, item, ct).ConfigureAwait(false);
        return await transport.DownloadAsync(request, item, destination, ct).ConfigureAwait(false)
            && await OfferAsync(peerId, item, ct).ConfigureAwait(false) == offer;
    }

    private sealed record Source(Guid Peer, Uri Address, string LinkId, long PolicyRevision, Uri? PublicFile);

    private async Task<Source?> OfferAsync(Guid peerId, FederationCatalogItem item, CancellationToken ct)
    {
        if (releases() is null || !await availability.HasAsync("updates", ct).ConfigureAwait(false)
            || await store.FindExchangeAsync(peerId, ct).ConfigureAwait(false) is not { Credentials: { } link, Error: null } state
            || !Permitted(state, send: false)
            || FederationProtocol.Address(state.Peer.HttpsAddress) is not { } address
            || Offered(sync.Answer(state).Exchange.Catalogs, item) is not { } catalog)
        {
            return null;
        }

        var file = catalog.PublishToClients && catalog.ServicePath is { } path
            ? PublicFile(address, path, catalog.ServicePort, item) : null;
        return new Source(peerId, address, link.LinkId, state.Policy.Revision, file);
    }

    private static Uri PublicFile(Uri address, string path, int? port, FederationCatalogItem item)
    {
        var segments = item.Id.Split(':');
        var location = new UriBuilder(address)
        {
            Port = port ?? address.Port,
            Path = string.Join("/", new[] { path.Trim('/'), "releases", segments[0], segments[1] }.Where(part => part.Length > 0)),
        };
        return location.Uri;
    }

    private async Task<HttpRequestMessage> RequestAsync(Source source, FederationCatalogItem item, CancellationToken ct)
    {
        if (source.PublicFile is { } file)
        {
            return new HttpRequestMessage(HttpMethod.Get, file);
        }

        var identity = await store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
        var message = new FederationUpdateRequest(1, identity.ServerId, source.Peer, source.LinkId,
            time.GetUtcNow(), FederationSignatures.NewNonce(), item);
        return new HttpRequestMessage(HttpMethod.Post, new Uri(source.Address, "api/federation/exchange/update-file"))
        {
            Content = JsonContent.Create(FederationSignatures.SignDocument(identity, message), options: FederationProtocol.Json),
        };
    }

    internal static async Task<IResult> SendAsync(HttpContext http, FederationSignedMessage request,
        FederationUpdateTransfer transfer, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.IsHttps)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        return await transfer.AcceptAsync(request, ct).ConfigureAwait(false);
    }

    private async Task<IResult> AcceptAsync(FederationSignedMessage request, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (request.SenderId == Guid.Empty
            || await store.FindExchangeAsync(request.SenderId, ct).ConfigureAwait(false) is not { Credentials: { } link } state
            || !Permitted(state, send: true)
            || signatures.VerifyDocument<FederationUpdateRequest>(request, state, FederationProtocol.MaxBodyBytes)
                is not { TransferVersion: 1 } message
            || message.SenderId != state.Peer.Id || message.LinkId != link.LinkId
            || message.RecipientId != await store.GetIdentityAsync(ct).ConfigureAwait(false)
            || !FederationSignatures.Fresh(message.SentAt, now) || !FederationSignatures.ValidNonce(message.Nonce)
            || !FederationCatalogContract.Valid([new FederationCatalog("updates", true, [message.Item])])
            || !Reserve(message, now) || !await availability.HasAsync("updates", ct).ConfigureAwait(false))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        try
        {
            if (releases() is not { } local
                || Offered(await catalogs.ReadAsync(["updates"], ct).ConfigureAwait(false), message.Item) is null
                || await store.FindExchangeAsync(request.SenderId, ct).ConfigureAwait(false) is not { } current
                || current.Policy.Revision != state.Policy.Revision || current.Credentials?.LinkId != link.LinkId)
            {
                return Results.StatusCode(StatusCodes.Status409Conflict);
            }

            return Open(local, message.Item);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ReleaseRefused)
        {
            logger.LogWarning(ex, "Release {File} is unavailable for {PeerId}", message.Item.Id, request.SenderId);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static bool Permitted(FederationExchangeState state, bool send) =>
        FederationSync.Roles(state).Any(role => role.Role == "updates"
            && (role.Direction == "both" || role.Direction == (send ? "send" : "receive")))
        && state.Policy.Roles.Any(role => role.Role == "updates" && (send ? role.SendCatalog : role.ReceiveCatalog));

    private static FederationCatalog? Offered(FederationCatalog[] catalogs, FederationCatalogItem item) =>
        catalogs.SingleOrDefault(catalog => catalog is { Role: "updates", Available: true } && catalog.Items.Contains(item));

    private static IResult Open(ReleaseStore local, FederationCatalogItem item)
    {
        var parts = item.Id.Split(':');
        var root = new DirectoryInfo(Path.Combine(local.Directory, ReleaseStore.Folder));
        var release = new DirectoryInfo(Path.Combine(root.FullName, parts[0]));
        var file = new FileInfo(Path.Combine(release.FullName, parts[1]));
        if (root.LinkTarget is not null || release.LinkTarget is not null || file.LinkTarget is not null
            || !file.Exists || file.Length != item.Bytes || local.ResolveIn(parts[0], parts[1]) != file.FullName)
        {
            return Results.NotFound();
        }

        return Results.File(File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete),
            "application/octet-stream");
    }

    private static bool Reserve(FederationUpdateRequest request, DateTimeOffset now)
    {
        lock (Requests)
        {
            foreach (var key in Requests.Where(entry => entry.Value < now).Select(entry => entry.Key).ToArray())
            {
                Requests.Remove(key);
            }

            return Requests.Count < 4096 && Requests.TryAdd((request.SenderId, request.Nonce),
                request.SentAt + FederationSignatures.MessageLifetime);
        }
    }
}
