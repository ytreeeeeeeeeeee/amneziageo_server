using AmneziaGeo.Server.Core.Tls;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Awg.Client;
using System.Security.Cryptography;
using System.Text;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Core.Proxy;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Api.Proxies;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Core.Panel;

namespace AmneziaGeo.Server.Api.Services;

/// <summary>
/// Publishes the proxies assigned to a client.
/// </summary>
public sealed class ProxyOffer : IHelloFeature
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };
    private static readonly ConcurrentDictionary<(string Source, string Identity, string Issuer), ProxySourceProof> Proofs = new();

    private readonly IServiceScopeFactory _scopes;
    private readonly bool _modern;
    private readonly FrontOptions? _options;

    /// <summary>
    /// ctor
    /// </summary>
    public ProxyOffer(IServiceScopeFactory scopes, bool modern = false, FrontOptions? options = null)
    {
        _scopes = scopes;
        _modern = modern;
        _options = options;
    }

    /// <inheritdoc/>
    public string Name => _modern ? "proxiesV2" : FeatureNames.Proxies;

    /// <inheritdoc/>
    public async ValueTask<object?> OfferAsync(HelloPeer peer, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        return await BuildAsync(scope.ServiceProvider, peer.Endpoint, peer.Client, peer.Template,
            peer.Context.Request.Host.Host, _modern, _options?.Enabled != false, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the proxy list carried in an exported configuration.
    /// </summary>
    public static async Task<string?> ConfigAsync(IServiceProvider services, ServerConfig endpoint, TunnelClient client,
        ClientTemplate? template, string host, CancellationToken ct)
    {
        if (!endpoint.IsEnabled || !client.IsEnabled || !Automatic(client, template))
        {
            return null;
        }

        var feature = (ProxiesFeatureV2)await BuildAsync(services, endpoint, client, template, host, modernOffer: true,
            services.GetService<FrontOptions>()?.Enabled != false, ct).ConfigureAwait(false);
        return Encode(feature);
    }

    internal static async Task<Dictionary<long, string>> ConfigsAsync(
        IServiceProvider services,
        IReadOnlyList<ServerConfig> endpoints,
        IReadOnlyList<TunnelClient> members,
        IReadOnlyDictionary<long, ClientTemplate> templates,
        string host,
        CancellationToken ct)
    {
        var active = endpoints.Where(endpoint => endpoint.IsEnabled).ToDictionary(endpoint => endpoint.Id);
        var profiles = members.Where(client => client.IsEnabled && client.PrivateKey.Length > 0 && active.ContainsKey(client.ConfigId))
            .Select(client => (Client: client, Template: templates.GetValueOrDefault(client.TemplateId ?? 0)))
            .Where(profile => Automatic(profile.Client, profile.Template)).ToArray();
        var offers = new Dictionary<long, string>();
        if (profiles.Length == 0)
        {
            return offers;
        }

        var ids = profiles.SelectMany(profile => ProxyIds(profile.Client, profile.Template)).Distinct().ToArray();
        var enabled = services.GetService<FrontOptions>()?.Enabled != false;
        var store = services.GetRequiredService<TransportProxyStore>();
        var identity = await store.IdentityAsync(ct).ConfigureAwait(false);
        var selected = enabled && ids.Length > 0
            ? await store.SelectedAsync(ids, ct).ConfigureAwait(false) : Array.Empty<TransportProxyEntity>();
        var naming = selected.Count == 0 ? string.Empty
            : (await services.GetRequiredService<PanelStore>().ReadAsync(ct).ConfigureAwait(false)).ProxyNameTemplate;
        var policies = await store.TargetsAsync(selected, ct).ConfigureAwait(false);
        var byId = selected.ToDictionary(proxy => proxy.Id);
        var catalog = new OfferCatalog(identity, byId, policies, naming);

        foreach (var (client, template) in profiles)
        {
            var endpoint = active[client.ConfigId];
            var feature = (ProxiesFeatureV2)await BuildAsync(services, endpoint, client, template, host,
                modernOffer: true, enabled, ct, catalog).ConfigureAwait(false);
            if (Encode(feature) is { } encoded)
            {
                offers.Add(client.Id, encoded);
            }
        }

        return offers;
    }

    private static string? Encode(ProxiesFeatureV2 feature)
    {
        if (feature.Proof is null)
        {
            return null;
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(feature, Json);
        return Convert.ToBase64String(bytes);
    }

    private static IReadOnlyList<long> ProxyIds(TunnelClient client, ClientTemplate? template) =>
        client.ProxyIds ?? template?.ProxyIds ?? [];

    private static async Task<object> BuildAsync(
        IServiceProvider services,
        ServerConfig endpoint,
        TunnelClient client,
        ClientTemplate? template,
        string host,
        bool modernOffer,
        bool enabled,
        CancellationToken ct,
        OfferCatalog? catalog = null)
    {
        host = host.Trim('[', ']');
        var automatic = Automatic(client, template);
        var store = services.GetRequiredService<TransportProxyStore>();
        var identity = catalog?.Identity ?? await store.IdentityAsync(ct).ConfigureAwait(false);
        var ids = ProxyIds(client, template);
        var selected = catalog is not null ? catalog.Selected(ids)
            : enabled ? await store.SelectedAsync(ids, ct).ConfigureAwait(false) : Array.Empty<TransportProxyEntity>();
        if (selected.Count == 0 && modernOffer)
        {
            return new ProxiesFeatureV2(2, identity.Source, [], Proof(identity, endpoint), automatic);
        }

        var panel = services.GetService<PanelSettings>() ?? new PanelSettings();
        var naming = catalog?.Naming
            ?? (await services.GetRequiredService<PanelStore>().ReadAsync(ct).ConfigureAwait(false)).ProxyNameTemplate;
        var options = services.GetService<WebOptions>() ?? new WebOptions();
        var chain = Listening.Chain(options, panel);
        var key = Listening.Key(options, panel);
        var validated = new List<(TransportProxyEntity Proxy, string Host, string Pin)>();
        foreach (var proxy in selected)
        {
            var proxyHost = proxy.Host.Length > 0 ? proxy.Host : host;
            if (Uri.CheckHostName(proxyHost) == UriHostNameType.Unknown
                || ProxySecurity.Check(proxy, out var pin, chain, key, publicName: host, selection: services.GetService<CertificateSelection>()) is not null)
            {
                continue;
            }

            validated.Add((proxy, proxyHost, pin));
        }

        var policies = catalog?.Policies;
        if (policies is null)
        {
            var validProxies = validated.Select(item => item.Proxy).ToArray();
            policies = await store.TargetsAsync(validProxies, ct).ConfigureAwait(false);
        }
        var named = validated.Where(item => !automatic || ProxyTargetRules.Allows(policies[item.Proxy.Id], endpoint.Host, endpoint.ListenPort)
            && (item.Proxy.Hosted || item.Proxy.AllowAnonymous || item.Proxy.UpstreamCredential.Length > 0));
        if (modernOffer)
        {
            var modern = named.Where(item => item.Proxy.Transport is "websocket" or "quic" || item.Proxy.IsHttpV2)
                .Select(item =>
            {
                var proxy = item.Proxy;
                return new ProxyItemV2(proxy.Id.ToString(CultureInfo.InvariantCulture), ProxyText.Title(proxy, naming, item.Host),
                    proxy.IsHttp ? "http" : proxy.Transport, item.Host, proxy.Port, proxy.Path,
                    new ProxyTlsV2(proxy.UsesCertificate, proxy.ServerName.Length > 0 ? proxy.ServerName : item.Host, item.Pin),
                    new ProxyAuth(proxy.IsHttp ? "hmac-sha256-v2" : "bearer", Credential(proxy, client.Id)),
                    proxy.UpdatedUtc, proxy.IsHttp ? new ProxyHttp(2, proxy.HttpMethod, proxy.HttpMethod == "GET" ? "header" : "body") : null,
                    proxy.Transport == "quic" ? new ProxyQuic(1, "webtransport", "framed-stream") : null,
                    policies[proxy.Id] is { Restricted: true } targets ? targets : null,
                    ProxyTargetRules.Mode(ProxyTargetRules.Read(proxy.TargetsJson)), proxy.AllowAnonymous);
            }).ToArray();
            return new ProxiesFeatureV2(2, identity.Source, modern, Proof(identity, endpoint), automatic);
        }

        var items = named.Where(item => item.Proxy.Transport == "websocket" && item.Proxy.UsesCertificate
            || item.Proxy.IsHttpV2 && item.Proxy.HttpMethod == "GET").Select(item =>
        {
            var proxy = item.Proxy;
            return
            new ProxyItem(
                proxy.Id.ToString(CultureInfo.InvariantCulture), ProxyText.Title(proxy, naming, item.Host), proxy.IsHttp ? "xhttp" : proxy.Transport,
                item.Host, proxy.Port, proxy.Path,
                new ProxyTls(proxy.ServerName.Length > 0 ? proxy.ServerName : item.Host, item.Pin),
                new ProxyAuth(proxy.IsHttp ? "vless" : "bearer", Credential(proxy, client.Id)),
                proxy.UpdatedUtc,
                proxy.IsHttp ? new ProxyXHttp("packet-up", "GET", "header", proxy.UsesCertificate ? "https" : "http") : null,
                policies[proxy.Id] is { Restricted: true } targets ? targets : null,
                ProxyTargetRules.Mode(ProxyTargetRules.Read(proxy.TargetsJson)), proxy.AllowAnonymous);
        }).ToArray();
        return new ProxiesFeature(1, identity.Source, items, Proof(identity, endpoint));
    }

    private sealed record OfferCatalog(
        ProxySourceEntity Identity,
        IReadOnlyDictionary<long, TransportProxyEntity> Proxies,
        IReadOnlyDictionary<long, ProxyTargets?> Policies,
        string Naming)
    {
        public IReadOnlyList<TransportProxyEntity> Selected(IReadOnlyList<long> ids) =>
            [.. ids.Distinct().Where(Proxies.ContainsKey).Select(id => Proxies[id])];
    }

    private static bool Automatic(TunnelClient client, ClientTemplate? template) => client.ProxyIds is not null || template?.ProxyFailover == true;

    private static string Credential(TransportProxyEntity proxy, long clientId) => proxy.AllowAnonymous
        ? ProxyAccess.AnonymousCredential
        : !proxy.Hosted && proxy.UpstreamCredential.Length > 0 ? proxy.UpstreamCredential : TransportProxyStore.Credential(proxy, clientId);

    private static ProxySourceProof? Proof(ProxySourceEntity identity, ServerConfig endpoint)
    {
        var issuer = endpoint.PublicKey;
        if (!Curve25519.IsKey(issuer) || !Curve25519.IsKey(endpoint.PrivateKey)
            || !string.Equals(issuer, Curve25519.PublicOf(endpoint.PrivateKey), StringComparison.Ordinal))
        {
            return null;
        }

        var stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.IdentityKey)));
        return Proofs.GetOrAdd((identity.Source, stamp, issuer), _ => Sign(identity, issuer));
    }

    private static ProxySourceProof Sign(ProxySourceEntity identity, string issuer)
    {
        var bytes = Convert.FromBase64String(identity.IdentityKey);
        try
        {
            using var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(bytes, out var read);
            if (read != bytes.Length)
            {
                throw new InvalidOperationException("the proxy catalog identity key is invalid");
            }

            var body = Encoding.UTF8.GetBytes("amneziageo.proxy-source.v1\n" + identity.Source + "\n" + issuer);
            var signature = key.SignData(body, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new ProxySourceProof(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), issuer,
                Convert.ToBase64String(signature));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}

/// <summary>
/// Describes the proxy catalog published by a server.
/// </summary>
public sealed record ProxiesFeature(int Version, string Source, IReadOnlyList<ProxyItem> Items, ProxySourceProof? Proof = null);

/// <summary>
/// Binds the catalog identity to a WireGuard interface.
/// </summary>
public sealed record ProxySourceProof(string PublicKey, string Issuer, string Signature);

/// <summary>
/// Describes a public transport proxy.
/// </summary>
public sealed record ProxyItem(
    string Id, string Name, string Transport, string Host, int Port, string Path,
    ProxyTls Tls, ProxyAuth Auth, DateTimeOffset Updated, ProxyXHttp? Xhttp = null, ProxyTargets? Targets = null, string Scope = "any", bool Anonymous = false);

/// <summary>
/// Describes the TLS identity of a proxy.
/// </summary>
public sealed record ProxyTls(string ServerName, string Pin);

/// <summary>
/// Carries the transport credential of a client.
/// </summary>
public sealed record ProxyAuth(string Scheme, string Credential, string Header = "Authorization");

/// <summary>
/// Describes the HTTP requests of an XHTTP proxy.
/// </summary>
public sealed record ProxyXHttp(
    string Mode,
    [property: System.Text.Json.Serialization.JsonPropertyName("uplinkHTTPMethod")] string UplinkHttpMethod,
    string UplinkDataPlacement, string Scheme = "https", int Version = 2);


public sealed record ProxiesFeatureV2(int Version, string Source, IReadOnlyList<ProxyItemV2> Items, ProxySourceProof? Proof, bool Automatic = false);

public sealed record ProxyItemV2(string Id, string Name, string Transport, string Host, int Port, string Path,
    ProxyTlsV2 Tls, ProxyAuth Auth, DateTimeOffset Updated, ProxyHttp? Http, ProxyQuic? Quic, ProxyTargets? Targets, string Scope = "any", bool Anonymous = false);

public sealed record ProxyTlsV2(bool Enabled, string ServerName, string Pin);

public sealed record ProxyHttp(int Version, string Method, string DataPlacement);

public sealed record ProxyQuic(int Version, string Protocol, string Datagrams);
