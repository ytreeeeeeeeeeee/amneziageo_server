using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using AmneziaGeo.Server.Api.ClientUpdates;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Device;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Routing.Firewall;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;

namespace AmneziaGeo.Server.Api.Services;

/// <summary>
/// Offers release sources for the requesting interface.
/// </summary>
public sealed class UpdatesOffer : IHelloFeature
{
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(500);

    private readonly ClientUpdateState _state;
    private readonly PanelSettings _panel;
    private readonly TunnelFirewall? _firewall;
    private readonly ListenPlan? _listen;
    private readonly PanelCertificates? _certificates;
    private readonly CertificateSelection? _selection;
    private readonly ILogger<UpdatesOffer> _logger;

    /// <summary>
    /// ctor
    /// </summary>
    public UpdatesOffer(
        ClientUpdateState state,
        PanelSettings panel,
        TunnelFirewall? firewall = null,
        ListenPlan? listen = null,
        PanelCertificates? certificates = null,
        CertificateSelection? selection = null,
        ILogger<UpdatesOffer>? logger = null)
    {
        _state = state;
        _panel = panel;
        _firewall = firewall;
        _listen = listen;
        _certificates = certificates;
        _selection = selection;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<UpdatesOffer>.Instance;
    }

    /// <inheritdoc/>
    public string Name => FeatureNames.Updates;

    /// <inheritdoc/>
    public async ValueTask<object?> OfferAsync(HelloPeer peer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(peer);

        var host = peer.Context.Request.Host.Host;
        return await SourcesAsync(host, [peer.Endpoint], peer.Client, peer.Context, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Encodes the sources delivered with a configuration.
    /// </summary>
    internal static async Task<string?> ConfigAsync(
        IServiceProvider? services,
        PanelSettings panel,
        string host,
        IReadOnlyList<ServerConfig> endpoints,
        TunnelClient? client,
        CancellationToken ct)
    {
        if (services?.GetService<ClientUpdateState>() is not { } state)
        {
            return null;
        }

        var offer = services.GetService<UpdatesOffer>() ?? new UpdatesOffer(state, panel);
        var feature = await offer.SourcesAsync(host, endpoints, client, null, ct).ConfigureAwait(false);
        if (feature is null)
        {
            return null;
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(feature.Sources, JsonSerializerOptions.Web);
        return Base64Url.EncodeToString(bytes);
    }

    private async ValueTask<UpdatesFeature?> SourcesAsync(
        string host,
        IReadOnlyList<ServerConfig> endpoints,
        TunnelClient? client,
        HttpContext? context,
        CancellationToken ct)
    {
        var settings = _state.Current;
        if (!settings.IsEnabled || (settings.Own && settings.LinkedOnly))
        {
            return null;
        }

        var sources = new List<UpdateSourceFeature>();
        var port = settings.PortOr(_panel.Port);
        var url = ClientUpdateAnswers.Url(settings, _panel, host);
        var excluded = default(IPAddress);
        if ((!settings.Own || _state.Store is { HasDownloadToken: false })
            && Uri.TryCreate(url, UriKind.Absolute, out var primary) && primary.UserInfo.Length == 0)
        {
            var presented = context?.Features.Get<ISslStreamFeature>()?.SslStream.LocalCertificate;
            var pin = settings.Own ? Pin(presented) : _state.Pin;
            if (settings.Own && IPAddress.TryParse(primary.IdnHost, out var address)
                && Local(endpoints, address) is { } target)
            {
                var remote = context?.Connection.RemoteIpAddress;
                var source = PeerAddress(client, remote, target.Range);
                if (await BlockedAsync(target.Name, source, address, port, ct).ConfigureAwait(false))
                {
                    excluded = address;
                }
                else
                {
                    pin = ListenerPin(address, port, presented);
                }
            }

            if (excluded is null)
            {
                var first = new UpdateSourceFeature(url, settings.Default, pin);
                sources.Add(first);
            }
        }

        foreach (var source in settings.AdditionalSources)
        {
            var uri = new Uri(source.Url);
            if (excluded is not null && uri.Port == port && IPAddress.TryParse(uri.IdnHost, out var other) && excluded.Equals(other))
            {
                continue;
            }

            var directory = DirectoryUrl(uri);
            var additional = new UpdateSourceFeature(directory, false, source.Pin);
            sources.Add(additional);
        }

        var distinct = sources.DistinctBy(Key, StringComparer.Ordinal).ToArray();
        return distinct.FirstOrDefault() is { } preferred
            ? new UpdatesFeature(preferred.Url, preferred.Default, preferred.Pin, distinct)
            : null;
    }

    private static string Key(UpdateSourceFeature source)
    {
        var uri = new Uri(source.Url);
        return DirectoryUrl(uri);
    }

    private static string DirectoryUrl(Uri uri) => uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/";

    private static (string Name, AwgAllowedIp Range)? Local(IReadOnlyList<ServerConfig> endpoints, IPAddress address)
    {
        foreach (var endpoint in endpoints)
        {
            foreach (var text in endpoint.Address)
            {
                if (AwgAllowedIp.TryParse(text, out var range) && range.Address.Equals(address))
                {
                    return (endpoint.Name, range);
                }
            }
        }

        return null;
    }

    private static AwgAllowedIp PeerAddress(
        TunnelClient? client,
        IPAddress? remote,
        AwgAllowedIp range)
    {
        var peer = remote?.IsIPv4MappedToIPv6 == true ? remote.MapToIPv4() : remote;
        var first = default(AwgAllowedIp);
        foreach (var text in client?.Address ?? [])
        {
            if (AwgAllowedIp.TryParse(text, out var source) && source.IsSix == range.IsSix)
            {
                if (source.Address.Equals(peer))
                {
                    return source;
                }

                first ??= source;
            }
        }

        return first ?? range.Network();
    }

    private async Task<bool> BlockedAsync(
        string inbound,
        AwgAllowedIp source,
        IPAddress address,
        int port,
        CancellationToken ct)
    {
        if (port == _panel.Port && _listen?.Accepts(address, port) == false)
        {
            return true;
        }

        if (_firewall is null)
        {
            return false;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Budget);
        try
        {
            var state = await _firewall.InputAsync(inbound, source, address, port, limit.Token).ConfigureAwait(false);
            return TunnelFirewall.NeedsAttention(state);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Update access check timed out for {Interface} on TCP {Port}", inbound, port);
            return false;
        }
    }

    private string ListenerPin(IPAddress address, int port, X509Certificate? presented)
    {
        try
        {
            var local = new IPEndPoint(address, port);
            var running = port == _panel.Port ? _certificates?.Running : _state.Certificate ?? _certificates?.Running;
            var certificate = _selection is null ? running?.Current() :
                _selection.Resolve(TlsTransport.Tcp, local, null, assigned => assigned.Certificate, () => running?.Current());
            var selected = certificate ?? presented;
            return Pin(selected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidOperationException)
        {
            _logger.LogDebug(ex, "Could not read the update certificate on TCP {Port}", port);
            return string.Empty;
        }
    }

    private static string Pin(X509Certificate? certificate)
    {
        if (certificate is null)
        {
            return string.Empty;
        }

        var digest = certificate.GetCertHash(HashAlgorithmName.SHA256);
        return Convert.ToHexStringLower(digest);
    }
}
