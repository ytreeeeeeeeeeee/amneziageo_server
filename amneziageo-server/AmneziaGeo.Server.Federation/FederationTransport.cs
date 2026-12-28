using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed record FederationReply<T>(HttpStatusCode Status, T? Data, bool TransportProofs = false);

internal interface IFederationTransport
{
    Task<FederationReply<T>?> CallAsync<T>(
        Uri panel, string action, string? token, object? body, CancellationToken ct,
        int maxResponseBytes = FederationProtocol.MaxBodyBytes);

    Task<bool> DownloadAsync(HttpRequestMessage request, FederationCatalogItem item, Stream destination, CancellationToken ct) =>
        Task.FromResult(false);
}

internal sealed class FederationTransport(IConfiguration configuration, ILogger<FederationTransport> logger) : IFederationTransport
{
    private static readonly IPAddress AzureService = IPAddress.Parse("168.63.129.16");
    private static readonly IPAddress Ipv6Metadata = IPAddress.Parse("fd00:ec2::254");
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(6);

    public async Task<FederationReply<T>?> CallAsync<T>(
        Uri panel, string action, string? token, object? body, CancellationToken ct,
        int maxResponseBytes = FederationProtocol.MaxBodyBytes)
    {
        try
        {
            using var handler = Handler();
            using var client = new HttpClient(handler)
            {
                Timeout = Deadline,
                MaxResponseContentBufferSize = maxResponseBytes,
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(panel, "api/federation/exchange/" + action))
            {
                Content = JsonContent.Create(body ?? new { }, options: FederationProtocol.Json),
            };
            if (action == "sync")
            {
                request.Headers.Add(FederationReplicaSync.VersionHeader, "4");
            }

            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var reply = await client.SendAsync(request, ct).ConfigureAwait(false);
            if (!reply.IsSuccessStatusCode)
            {
                return new FederationReply<T>(reply.StatusCode, default);
            }

            var data = await reply.Content.ReadFromJsonAsync<T>(FederationProtocol.Json, ct).ConfigureAwait(false);
            var bound = action == "sync" && reply.Headers.TryGetValues(FederationReplicaSync.VersionHeader, out var versions)
                && versions.SequenceEqual(["4"]);
            return new FederationReply<T>(reply.StatusCode, data, bound);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested
            && ex is HttpRequestException or SocketException or JsonException or OperationCanceledException or NotSupportedException)
        {
            logger.LogDebug(ex, "Federation request failed for {Host}:{Port}", panel.IdnHost, panel.Port);
            return null;
        }
    }

    private SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = Deadline,
        ConnectCallback = ConnectAsync,
    };

    public async Task<bool> DownloadAsync(HttpRequestMessage request, FederationCatalogItem item, Stream destination, CancellationToken ct)
    {
        if (request.RequestUri is not { Scheme: "https", UserInfo.Length: 0 } address)
        {
            return false;
        }

        try
        {
            using var handler = Handler();
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(30));
            using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (reply.StatusCode != HttpStatusCode.OK || reply.Content.Headers.ContentEncoding.Count > 0
                || reply.Content.Headers.ContentLength is { } size && size != item.Bytes)
            {
                return false;
            }

            var source = await reply.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            return await CopyVerifiedAsync(source, destination, item, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested
            && ex is HttpRequestException or SocketException or IOException or OperationCanceledException)
        {
            logger.LogWarning(ex, "Release download failed for {Host}:{Port}", address.IdnHost, address.Port);
            return false;
        }
    }

    internal static async Task<bool> CopyVerifiedAsync(Stream source, Stream destination, FederationCatalogItem item, CancellationToken ct)
    {
        if (item.Bytes is not { } expected || !FederationCatalogContract.FileBytes(expected)
            || item.Sha256 is not { } digest || !FederationCatalogContract.FileDigest(digest))
        {
            return false;
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var buffer = new byte[64 * 1024];
        var remaining = expected;
        while (true)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(45));
            var count = await source.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
            if (count == 0)
            {
                return remaining == 0 && CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(digest));
            }

            if (count > remaining)
            {
                return false;
            }

            remaining -= count;
            hash.AppendData(buffer, 0, count);
            await destination.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
        }
    }

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = IPAddress.TryParse(endpoint.Host, out var literal)
            ? [literal]
            : await System.Net.Dns.GetHostAddressesAsync(endpoint.Host, ct).ConfigureAwait(false);
        var allowed = configuration.GetSection("Federation:AllowedPrivateAddresses").GetChildren()
            .Select(one => IPAddress.TryParse(one.Value, out var address) ? Normalize(address) : null)
            .OfType<IPAddress>()
            .ToHashSet();
        var lastFailure = default(SocketException);
        foreach (var address in addresses.Select(Normalize).Distinct())
        {
            if (!CanConnect(address, allowed))
            {
                continue;
            }

            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            var connected = false;
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), ct).ConfigureAwait(false);
                var stream = new NetworkStream(socket, ownsSocket: true);
                connected = true;
                return stream;
            }
            catch (SocketException ex)
            {
                lastFailure = ex;
            }
            finally
            {
                if (!connected)
                {
                    socket.Dispose();
                }
            }
        }

        throw new HttpRequestException("No allowed federation address could be reached", lastFailure);
    }

    internal static bool CanConnect(IPAddress input, IReadOnlySet<IPAddress> explicitlyAllowed)
    {
        var address = Normalize(input);
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 4)
        {
            if (bytes[0] is 0 or >= 224 || bytes[0] == 169 && bytes[1] == 254
                || address.Equals(AzureService))
            {
                return false;
            }

            var restricted = bytes[0] is 10 or 127
                || bytes[0] == 100 && bytes[1] is >= 64 and <= 127
                || bytes[0] == 172 && bytes[1] is >= 16 and <= 31
                || bytes[0] == 192 && (bytes[1] == 168 || bytes[1] == 0 && bytes[2] is 0 or 2)
                || bytes[0] == 198 && (bytes[1] is 18 or 19 || bytes[1] == 51 && bytes[2] == 100)
                || bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113;

            return !restricted || explicitlyAllowed.Contains(address);
        }

        if (IPAddress.IPv6Any.Equals(address) || address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6SiteLocal
            || address.Equals(Ipv6Metadata))
        {
            return false;
        }

        var global = (bytes[0] & 0xe0) == 0x20
            && !(bytes[0] == 0x20 && bytes[1] == 0x01 && (bytes[2] == 0 && bytes[3] == 0 || bytes[2] == 0x0d && bytes[3] == 0xb8))
            && !(bytes[0] == 0x20 && bytes[1] == 0x02);
        return global || explicitlyAllowed.Contains(address);
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
