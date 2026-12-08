using System.Net;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Core.Proxy;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Dal;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Api.Proxies;

/// <summary>
/// Validates transport proxy settings and route ownership.
/// </summary>
public sealed class ProxyRules
{
    private readonly AppDbContext db;
    private readonly CertificateSelection? _certificates;

    /// <summary>
    /// ctor
    /// </summary>
    public ProxyRules(AppDbContext context, CertificateSelection? certificates = null)
    {
        db = context;
        _certificates = certificates;
    }
    /// <summary>
    /// Returns the conflicting entity for a path.
    /// </summary>
    public async Task<string?> ConflictAsync(int port, string path, long id, long? legacy, CancellationToken ct)
    {
        var wanted = path.Trim().Trim('/');
        var proxies = await db.TransportProxies.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var proxy = proxies.FirstOrDefault(one => one.Id != id && (one.ListenPort == 0 ? one.Port : one.ListenPort) == port && Same(one.Path, wanted));
        if (proxy is not null)
        {
            return "proxy " + proxy.Name;
        }

        var endpoints = await db.Configs.AsNoTracking().Where(one => one.WebSocket).ToListAsync(ct).ConfigureAwait(false);
        var endpoint = endpoints.FirstOrDefault(one => one.Id != legacy && (one.ServicesPort == 0 ? one.ListenPort : one.ServicesPort) == port
            && Same(one.WebSocketPath.Length > 0 ? one.WebSocketPath : ConfigServices.OldPath, wanted));
        if (endpoint is not null)
        {
            return "websocket " + endpoint.Name;
        }

        var panel = await db.Panel.AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (panel is not null && panel.Port == port && Same(panel.Path, wanted))
        {
            return "panel";
        }

        var subscription = await db.Subscription.AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (subscription is { IsEnabled: true } && (!subscription.Separate || subscription.Port == port) && Same(subscription.Path, wanted))
        {
            return "subscriptions";
        }

        var updates = await db.ClientUpdates.AsNoTracking().FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return updates is { IsEnabled: true } && updates.Source == "own" && (updates.Port == 0 ? panel?.Port : updates.Port) == port
            && Same(updates.Path, wanted) ? "client updates" : null;
    }

    /// <summary>
    /// Returns the invalid proxy field.
    /// </summary>
    public static Failure? Check(TransportProxyEntity proxy)
    {
        if (proxy.Name.Trim().Length is 0 or > 64 || proxy.Name.Any(char.IsControl))
        {
            return new Failure("bad-proxy-name", "the proxy name must contain 1 to 64 characters");
        }

        if (proxy.Transport is not ("websocket" or "http" or "quic" or "xhttp"))
        {
            return new Failure("bad-proxy-transport", "the proxy transport is unknown");
        }

        if (proxy.Host.Length > 253 || !ProxyTargetRules.TryHost(proxy.Host, out _))
        {
            return new Failure("bad-proxy-host", "the proxy needs a public host");
        }

        if (proxy.Port is < 1 or > 65535)
        {
            return new Failure("bad-proxy-port", "the port must be between 1 and 65535");
        }

        if (proxy.ListenPort is < 0 or > 65535)
        {
            return new Failure("bad-proxy-listen-port", "the server port must be zero or between 1 and 65535");
        }

        if (proxy.OriginHttp && !proxy.IsHttp)
        {
            return new Failure("bad-proxy-transport", "HTTP origin requires an HTTP proxy");
        }

        if (!proxy.UsesTls)
        {
            return new("proxy-tls-required", "the proxy requires TLS");
        }

        if (!proxy.Hosted && proxy.UpstreamCredential.Length > 0
            && (proxy.UpstreamCredential.Length > 256
                || !proxy.UpstreamCredential.All(value => char.IsAsciiLetterOrDigit(value) || value is '-' or '_' or '.')
                || proxy.IsHttp && ProxyAccess.HttpIdentity(proxy.UpstreamCredential).Length == 0))
        {
            return new Failure("bad-upstream-credential", "the upstream proxy token format is invalid");
        }

        var path = proxy.Path.Trim().Trim('/');
        if (path.Length is 0 or > 64 || !path.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_')
            || path.Equals("api", StringComparison.OrdinalIgnoreCase))
        {
            return new Failure("bad-proxy-path", "the proxy path must be one segment of letters, digits, dashes or underscores");
        }

        if (proxy.IsHttp && (proxy.HttpMethod is not ("GET" or "POST") || proxy.ProtocolVersion != 2))
        {
            return new("proxy-protocol", "select HTTP GET or POST version 2 to convert a legacy proxy");
        }

        if (!proxy.IsHttp && proxy.ProtocolVersion is not (0 or 1))
        {
            return new("proxy-protocol", "the proxy protocol version is unsupported");
        }

        if (!proxy.IsHttp && proxy.HttpMethod != "GET")
        {
            return new("proxy-method", "the HTTP method belongs to HTTP proxies");
        }


        if (proxy.ServerName.Length > 0 && !ProxyTargetRules.TryHost(proxy.ServerName, out _))
        {
            return new Failure("bad-proxy-server-name", "the TLS server name is not a host");
        }

        if (!ProxyTargetRules.TryNormalize(ProxyTargetRules.Read(proxy.TargetsJson), out _))
        {
            return new Failure("bad-proxy-targets", "the proxy needs one to 64 valid UDP destinations");
        }

        return proxy.Pin.Length > 0 && (proxy.Pin.Length != 64 || !proxy.Pin.All(char.IsAsciiHexDigit))
            ? new Failure("bad-proxy-pin", "the certificate pin must be a SHA-256 digest") : null;
    }

    /// <summary>
    /// Returns the owner of a conflicting QUIC socket.
    /// </summary>
    public async Task<string?> QuicConflictAsync(TransportProxyEntity proxy, long id, CancellationToken ct, string chain = "", string key = "")
    {
        if (proxy.Transport != "quic" || !proxy.IsEnabled || !proxy.Hosted)
        {
            return null;
        }

        var port = proxy.ListenPort == 0 ? proxy.Port : proxy.ListenPort;
        var peers = await db.TransportProxies.AsNoTracking().Where(one => one.Id != id && one.IsEnabled && one.Hosted && one.Transport == "quic")
            .ToListAsync(ct).ConfigureAwait(false);
        var assigned = _certificates?.Assignments().Where(one => one.Binding.Transport == TlsTransport.Udp
            && one.Binding.Port == port && one.Certificate is not null).Select(one => one.Binding).ToArray() ?? [];
        var bindings = new CertificateBindings(assigned);
        var name = QuicCertificatePlan.Name(proxy.ServerName, proxy.Host);
        var files = Certificate(proxy, chain, key);
        foreach (var other in peers.Where(one => (one.ListenPort == 0 ? one.Port : one.ListenPort) == port))
        {
            var theirs = Certificate(other, chain, key);
            if (QuicHost.SameCertificate(theirs.Chain, theirs.Key, files.Chain, files.Key))
            {
                continue;
            }

            if (assigned.Length == 0)
            {
                return "QUIC proxies on one UDP port require the same certificate";
            }

            var otherName = QuicCertificatePlan.Name(other.ServerName, other.Host);
            if (!string.Equals(name, otherName, StringComparison.Ordinal))
            {
                continue;
            }

            if (name.Length > 0 && bindings.PickNamed(TlsTransport.Udp, null, port, name) is not null)
            {
                continue;
            }

            if (name.Length == 0 && HasDefault(bindings, proxy, port) && HasDefault(bindings, other, port))
            {
                continue;
            }

            return "QUIC proxies with the same TLS name on one UDP port require one certificate assignment";
        }

        return null;
    }

    private static bool HasDefault(CertificateBindings bindings, TransportProxyEntity proxy, int port) =>
        IPAddress.TryParse((proxy.ServerName.Length > 0 ? proxy.ServerName : proxy.Host).Trim('[', ']'), out var address)
        && bindings.PickDefault(TlsTransport.Udp, address, port) is not null;

    private static (string Chain, string Key) Certificate(TransportProxyEntity proxy, string chain, string key) =>
        (proxy.Certificate.Length > 0 ? proxy.Certificate : chain,
            proxy.CertificateKey.Length > 0 ? proxy.CertificateKey : proxy.Certificate.Length > 0 ? proxy.Certificate : key);

    public static string Field(string code) => code switch
    {
        "bad-proxy-name" or "name-taken" => "name",
        "bad-proxy-host" => "host",
        "bad-proxy-port" => "port",
        "bad-proxy-listen-port" or "proxy-listener-unavailable" => "listenPort",
        "bad-proxy-path" or "proxy-path-taken" => "path",
        "bad-proxy-server-name" or "proxy-certificate-name" => "serverName",
        "bad-proxy-pin" or "proxy-certificate-pin" => "pin",
        "bad-proxy-targets" => "targets",
        "bad-proxy-transport" or "proxy-protocol" or "proxy-method" => "transport",
        _ when code.StartsWith("proxy-certificate", StringComparison.Ordinal) || code is "quic-port-requires-one-certificate" or "proxy-tls-required" => "certificate",
        _ => "",
    };

    private static bool Same(string left, string right) => string.Equals(left.Trim('/'), right, StringComparison.OrdinalIgnoreCase);
}
