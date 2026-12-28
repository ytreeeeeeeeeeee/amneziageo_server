using System.Globalization;
using System.Net;
using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Core.Proxy;

namespace AmneziaGeo.Server.Api.Proxies;

internal sealed class ProxyExchange(string state) : IFederationCatalogSource, IFederationAvailability
{
    internal static WebApplication Create(string directory, IConfiguration settings, bool serve)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(settings.GetSection("Federation:AllowedPrivateAddresses").AsEnumerable());
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.AddStandaloneExchange(StandaloneFederation.OpenStandaloneExchange(directory, "proxy", true));
        var exchange = new ProxyExchange(directory);
        builder.Services.AddSingleton<IFederationAvailability>(exchange);
        builder.Services.AddSingleton<IFederationCatalogSource>(exchange);
        if (serve)
        {
            var port = settings.GetValue<int>("Federation:Port");
            if (!FederationCatalogContract.Port(port)
                || !IPAddress.TryParse(settings["Federation:Listen"] ?? "127.0.0.1", out var address)
                || string.IsNullOrWhiteSpace(settings["Federation:Certificate"])
                || string.IsNullOrWhiteSpace(settings["Federation:CertificateKey"]))
            {
                throw new InvalidDataException("Proxy exchange requires a listen address, port and TLS certificate with its key.");
            }

            var material = new AmneziaGeo.Server.Core.Tls.CertificateMaterial(
                File.ReadAllText(settings["Federation:Certificate"]!), File.ReadAllText(settings["Federation:CertificateKey"]!));
            var certificate = material.Load(DateTimeOffset.UtcNow);
            var chain = new System.Security.Cryptography.X509Certificates.X509Certificate2Collection();
            chain.ImportFromPem(material.Chain);
            chain.Remove(certificate);
            builder.WebHost.ConfigureKestrel(server =>
            {
                server.AddServerHeader = false;
                server.Limits.MaxRequestBodySize = FederationProtocol.MaxSyncBytes;
                server.Listen(address, port, listener => listener.UseHttps(https =>
                {
                    https.ServerCertificate = certificate;
                    https.ServerCertificateChain = chain;
                }));
            });
        }

        var app = builder.Build();
        app.MapFederationExchange(requireSigning: true);
        return app;
    }

    public Task<string[]> ReadAsync(CancellationToken ct) => Task.FromResult<string[]>(["proxy"]);

    public async Task<FederationCatalog[]> ReadAsync(IEnumerable<string> roles, CancellationToken ct)
    {
        if (!roles.Contains("proxy", StringComparer.Ordinal))
        {
            return [];
        }

        var file = Path.Combine(state, "status.json");
        if (File.Exists(file))
        {
            var snapshot = JsonSerializer.Deserialize<Snapshot>(
                await File.ReadAllTextAsync(file, ct).ConfigureAwait(false), ProxyCatalog.Json);
            var now = DateTimeOffset.UtcNow;
            if (snapshot is { Catalog: { Role: "proxy" } catalog } && snapshot.Updated <= now
                && snapshot.Updated > now.AddSeconds(-5) && FederationCatalogContract.Valid([catalog]))
            {
                return [catalog];
            }
        }

        return [new FederationCatalog("proxy", false, [])];
    }

    internal static FederationCatalog Publish(ProxyCatalog catalog, IReadOnlyDictionary<long, string> faults)
    {
        var items = new List<FederationCatalogItem>();
        foreach (var proxy in catalog.Proxies)
        {
            if (faults.ContainsKey(proxy.Id) || FederationCatalogContract.Host(proxy.Host) is not { } address
                || !ProxyTargetRules.TryNormalize(proxy.Targets, out var targets) || targets is { Local: true })
            {
                continue;
            }

            items.Add(new FederationCatalogItem(proxy.Id.ToString(CultureInfo.InvariantCulture), address, proxy.Port,
                Transport: proxy.Transport, RequiresAuth: !proxy.AllowAnonymous, TargetHashes: targets is { Restricted: true }
                    ? [.. targets.Destinations.Select(item => LinkedNodesOffer.Target(item.Host, item.Port))] : ["*"]));
            if (items.Count == FederationCatalogContract.MaxItems)
            {
                break;
            }
        }

        return new FederationCatalog("proxy", items.Count > 0, [.. items]);
    }

    private sealed record Snapshot(DateTimeOffset Updated, FederationCatalog? Catalog);
}
