using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Core.Proxy;
using AmneziaGeo.Server.Routing.Carrier;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Outbound;

namespace AmneziaGeo.Server.Api.Outbounds;

public sealed class LinkedHello(ILogger<LinkedHello> logger, TimeProvider time)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);

    public async Task<OutboundDiscovery> AskAsync(AwgOutboundConfig outbound, CancellationToken ct)
    {
        var discovery = outbound.Discovery;
        var service = discovery.Service;
        var port = service.Port == 0 ? outbound.Port : service.Port;
        if (!ProxyTargetRules.TryHost(outbound.Host, out var host) || port is < 1 or > 65535
            || !Curve25519.IsKey(outbound.PrivateKey) || !Curve25519.IsKey(outbound.PeerKey)
            || service.Pin.Length != 0 && !ValidPin(service.Pin)
            || service.ServerName.Length != 0 && !ProxyTargetRules.TryHost(service.ServerName, out _))
        {
            return Failed("hello-auth");
        }

        try
        {
            using var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectTimeout = Timeout,
                ConnectCallback = (context, token) => ConnectAsync(context, service, host, token),
            };
            using var client = new HttpClient(handler) { Timeout = Timeout, MaxResponseContentBufferSize = 524288 };
            var address = new UriBuilder("http", host, port, "/api/hello").Uri;
            var shared = PeerToken.Shared(outbound.PrivateKey, outbound.PeerKey);
            try
            {
                var now = time.GetUtcNow().ToUnixTimeSeconds();
                var key = Curve25519.PublicOf(outbound.PrivateKey);
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var nonce = PeerToken.Nonce();
                    var request = new HelloRequest(key, now, nonce, PeerToken.Proof(shared, key, now, nonce));
                    using var response = await client.PostAsJsonAsync(address, request, Json, ct).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        if (attempt == 0 && response.StatusCode == HttpStatusCode.Forbidden
                            && await response.Content.ReadFromJsonAsync<HelloFailure>(Json, ct).ConfigureAwait(false)
                                is { Error: "stale-time", Time: { } corrected })
                        {
                            now = corrected;
                            continue;
                        }

                        return Failed(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
                            ? "hello-auth" : "hello-unavailable");
                    }

                    var sealedAnswer = await response.Content.ReadFromJsonAsync<SealedAnswer>(Json, ct).ConfigureAwait(false);
                    if (sealedAnswer is not { Iv.Length: > 0, Data.Length: > 0 }
                        || PeerToken.Open(shared, nonce, sealedAnswer) is not { } reply)
                    {
                        return Failed("hello-bad-answer");
                    }

                    var offers = ReadOffers(reply, outbound);
                    if (offers is null)
                    {
                        return Failed("hello-bad-answer");
                    }

                    var checkedOffers = await ProbeAsync(offers, outbound, ct).ConfigureAwait(false);
                    return discovery with { CheckedUtc = time.GetUtcNow(), Fault = string.Empty, Offers = checkedOffers };
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(shared);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or SocketException or AuthenticationException or OperationCanceledException or JsonException or CryptographicException)
        {
            logger.LogDebug(ex, "Linked server hello failed for {OutboundId}", outbound.Id);
            return Failed(ex is JsonException or CryptographicException ? "hello-bad-answer" : "hello-unavailable");
        }

        return Failed("hello-auth");

        OutboundDiscovery Failed(string fault) => discovery with { CheckedUtc = time.GetUtcNow(), Fault = fault };
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, OutboundService service,
        string host, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        var tls = default(SslStream);
        try
        {
            await socket.ConnectAsync(context.DnsEndPoint, ct).ConfigureAwait(false);
            tls = new SslStream(new NetworkStream(socket, ownsSocket: true));
            var options = new SslClientAuthenticationOptions { TargetHost = service.ServerName.Length == 0 ? host : service.ServerName };
            if (service.Pin.Length > 0)
            {
                var pin = Convert.FromHexString(service.Pin);
                options.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null
                    && CryptographicOperations.FixedTimeEquals(certificate.GetCertHash(HashAlgorithmName.SHA256), pin);
            }
            await tls.AuthenticateAsClientAsync(options, ct).ConfigureAwait(false);
            return tls;
        }
        catch
        {
            if (tls is null)
            {
                socket.Dispose();
            }
            else
            {
                await tls.DisposeAsync().ConfigureAwait(false);
            }
            throw;
        }
    }

    private static IReadOnlyList<OutboundOffer>? ReadOffers(byte[] reply, AwgOutboundConfig outbound)
    {
        using var document = JsonDocument.Parse(reply);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (features.TryGetProperty("proxiesV2", out var modern))
        {
            var catalog = modern.Deserialize<ProxiesFeatureV2>(Json);
            return catalog is { Version: 2, Source.Length: > 0 and <= 128, Items: { } items }
                ? Catalog(catalog.Source, items.Select(one => one is null ? null : Offer(catalog.Source, one.Id, one.Name,
                    one.Transport, one.Host, one.Port, one.Path, one.Tls?.Enabled == true, one.Tls?.ServerName,
                    one.Tls?.Pin, one.Auth, one.Targets, one.Scope, outbound)))
                : null;
        }

        if (features.TryGetProperty("proxies", out var legacy))
        {
            var catalog = legacy.Deserialize<ProxiesFeature>(Json);
            return catalog is { Version: 1, Source.Length: > 0 and <= 128, Items: { } items }
                ? Catalog(catalog.Source, items.Select(one => one is null ? null : Offer(catalog.Source, one.Id, one.Name,
                    one.Transport, one.Host, one.Port, one.Path, one.Tls is not null, one.Tls?.ServerName,
                    one.Tls?.Pin, one.Auth, one.Targets, one.Scope, outbound)))
                : null;
        }

        return null;
    }

    private static IReadOnlyList<OutboundOffer>? Catalog(string source, IEnumerable<OutboundOffer?> offers)
    {
        if (source.Any(char.IsControl))
        {
            return null;
        }

        var all = offers.Take(129).ToArray();
        return all.Length > 128 || all.Any(one => one is null) || all.Select(one => one!.Id).Distinct(StringComparer.Ordinal).Count() != all.Length
            ? null : [.. all.OfType<OutboundOffer>()];
    }

    private static OutboundOffer? Offer(string source, string id, string name, string transport, string host, int port,
        string path, bool tls, string? serverName, string? pin, ProxyAuth? auth, ProxyTargets? targets, string? scope,
        AwgOutboundConfig outbound)
    {
        if (id is not { Length: > 0 and <= 128 } || id.Any(char.IsControl) || name is not { Length: <= 128 }
            || transport is not { Length: > 0 and <= 24 } || !ProxyTargetRules.TryHost(host, out var normalized)
            || port is < 1 or > 65535 || path is not { Length: <= 256 } || !ValidPath(path))
        {
            return null;
        }

        var sni = string.IsNullOrEmpty(serverName) ? normalized : serverName;
        var fingerprint = pin ?? string.Empty;
        var use = transport == "websocket" && tls && ProxyTargetRules.TryHost(sni, out _)
            && (fingerprint.Length == 0 || ValidPin(fingerprint))
            && (scope is null or "any" || targets is { Restricted: true })
            && ProxyTargetRules.Allows(targets, outbound.Host, outbound.Port)
            && auth is { Scheme: "bearer", Header: "Authorization", Credential.Length: > 0 and <= 512 }
            && auth.Credential.All(one => char.IsAsciiLetterOrDigit(one) || one is '.' or '-' or '_' or '+' or '/' or '=');
        var identity = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source + "\n" + id)));
        return new OutboundOffer(identity, name, transport, normalized, port, path.Trim('/'), sni, fingerprint,
            use ? auth!.Credential : string.Empty, use, null);
    }

    private static bool ValidPin(string pin) => pin.Length == 64 && pin.All(char.IsAsciiHexDigit);

    private static bool ValidPath(string path) =>
        path.All(one => char.IsAsciiLetterOrDigit(one) || one is '/' or '-' or '_' or '.') &&
        path.Split('/').All(one => one is not "." and not "..");

    private async Task<IReadOnlyList<OutboundOffer>> ProbeAsync(IReadOnlyList<OutboundOffer> offers, AwgOutboundConfig outbound, CancellationToken ct)
    {
        var checkedOffers = offers.ToArray();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(Timeout);
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, offers.Count),
                new ParallelOptions { CancellationToken = deadline.Token, MaxDegreeOfParallelism = 8 },
                async (index, token) =>
                {
                    var offer = checkedOffers[index];
                    if (!offer.Compatible)
                    {
                        return;
                    }
                    try
                    {
                        var addresses = await HostAddress.ResolveAsync(offer.Host, token).ConfigureAwait(false);
                        var front = new WsEndpoint(offer.Host, offer.Port, offer.Path, string.Empty) { ServerName = offer.ServerName };
                        var reached = (await WsCarrier.ProbeAsync(front, addresses, outbound.Port,
                            () => "Bearer " + offer.Credential, null, token, outbound.Host.Trim('[', ']'), offer.Pin,
                            Timeout / addresses.Length).ConfigureAwait(false))
                            .Outcome == WsFrontOutcome.Ok;
                        checkedOffers[index] = offer with { Reached = reached };
                    }
                    catch (Exception ex) when (ex is SocketException or ArgumentException or HostNetworkException)
                    {
                        logger.LogDebug(ex, "Linked proxy check failed for {OutboundId}", outbound.Id);
                        checkedOffers[index] = offer with { Reached = false };
                    }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Linked proxy checks timed out for {OutboundId}", outbound.Id);
        }

        return checkedOffers;
    }
}
