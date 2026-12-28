using System.Globalization;
using System.Text.Json;
using AmneziaGeo.Server.Api.ClientUpdates;
using AmneziaGeo.Server.Api.Components;
using AmneziaGeo.Server.Api.Proxies;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Host;
using Microsoft.EntityFrameworkCore;

namespace AmneziaGeo.Server.Api.Federation;

internal sealed class FederationCatalogs(
    AppDbContext db,
    EndpointRuntime vpn,
    IHostNetwork network,
    ClientUpdateState updates,
    SubscriptionState subscriptions,
    ComponentRuntime components,
    ILogger<FederationCatalogs> logger,
    ServiceServer? services = null) : IFederationCatalogSource
{
    internal const int MaxItems = FederationCatalogContract.MaxItems;

    public async Task<FederationCatalog[]> ReadAsync(IEnumerable<string> roles, CancellationToken ct)
    {
        var requested = roles.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var embeddedProxy = components.EmbeddedProxy;
        var standalone = requested.Contains("proxy", StringComparer.Ordinal) && !embeddedProxy
            || requested.Contains("updates", StringComparer.Ordinal) && updates.Store is null
            || requested.Contains("subscriptions", StringComparer.Ordinal) && !LocalSubscription();
        var installed = standalone ? await ComponentsAsync(ct).ConfigureAwait(false) : ComponentCatalog.Empty;
        var catalogs = new List<FederationCatalog>(requested.Length);
        foreach (var role in requested)
        {
            ct.ThrowIfCancellationRequested();
            catalogs.Add(role switch
            {
                "amnezia" => await ReadVpnAsync(ct).ConfigureAwait(false),
                "updates" => ReadUpdates(installed.Updates, ct),
                "subscriptions" => ReadSubscriptionService(role, installed.Subscriptions),
                "proxy" when embeddedProxy => await ReadProxiesAsync(ct).ConfigureAwait(false),
                "proxy" => await ReadStandaloneProxyAsync(installed.Proxy, ct).ConfigureAwait(false),
                _ => throw new ArgumentOutOfRangeException(nameof(roles)),
            });
        }

        return [.. catalogs];
    }

    private async Task<FederationCatalog> ReadVpnAsync(CancellationToken ct)
    {
        if (vpn.Status is not { Running: true, Settled: true })
        {
            return new FederationCatalog("amnezia", false, []);
        }

        var endpoints = db.Configs.AsNoTracking()
            .Where(config => config.IsEnabled && !config.UdpPrivate && config.Host != string.Empty)
            .OrderBy(config => config.Id)
            .Select(config => new { config.Id, config.Host, config.ListenPort, config.Name })
            .AsAsyncEnumerable();
        var items = new List<FederationCatalogItem>(MaxItems);
        await foreach (var endpoint in endpoints.WithCancellation(ct).ConfigureAwait(false))
        {
            if (endpoint.Id > 0 && FederationCatalogContract.Host(endpoint.Host) is { } address && FederationCatalogContract.Port(endpoint.ListenPort) && network.IsUp(endpoint.Name))
            {
                items.Add(new FederationCatalogItem(endpoint.Id.ToString(CultureInfo.InvariantCulture), address, endpoint.ListenPort));
                if (items.Count == MaxItems)
                {
                    break;
                }
            }
        }

        return new FederationCatalog("amnezia", items.Count > 0, [.. items]);
    }

    private async Task<FederationCatalog> ReadStandaloneProxyAsync(ComponentStatus status, CancellationToken ct)
    {
        if (RunningStandalone(status))
        {
            try
            {
                var exchange = new ProxyExchange(Environment.GetEnvironmentVariable("PROXY_STATE") ?? "/var/lib/amneziageo-proxy");
                var catalog = await exchange.ReadAsync(["proxy"], ct).ConfigureAwait(false);
                return catalog.Single();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                logger.LogWarning(ex, "The standalone proxy catalog is unavailable");
            }
        }

        return new FederationCatalog("proxy", false, []);
    }

    private async Task<FederationCatalog> ReadProxiesAsync(CancellationToken ct)
    {
        var endpoints = db.TransportProxies.AsNoTracking()
            .Where(item => item.IsEnabled && item.Hosted && item.Host != string.Empty)
            .OrderBy(item => item.Position).ThenBy(item => item.Id)
            .Take(MaxItems)
            .ToArrayAsync(ct);
        var proxies = await endpoints.ConfigureAwait(false);
        var policies = await new TransportProxyStore(db).TargetsAsync(proxies, ct).ConfigureAwait(false);
        var items = new List<FederationCatalogItem>(MaxItems);
        var faults = services?.Faults;
        foreach (var endpoint in proxies)
        {
            if (faults?.ContainsKey(-endpoint.Id) == true || FederationCatalogContract.Host(endpoint.Host) is not { } address
                || !FederationCatalogContract.Port(endpoint.Port) || endpoint.Transport is not ("websocket" or "http" or "xhttp" or "quic"))
            {
                continue;
            }

            items.Add(new FederationCatalogItem(endpoint.Id.ToString(CultureInfo.InvariantCulture), address, endpoint.Port,
                Transport: endpoint.Transport, RequiresAuth: !endpoint.AllowAnonymous,
                TargetHashes: policies[endpoint.Id] is { Restricted: true } policy
                    ? [.. policy.Destinations.Select(item => LinkedNodesOffer.Target(item.Host, item.Port))] : ["*"]));
            if (items.Count == MaxItems)
            {
                break;
            }
        }

        return new FederationCatalog("proxy", items.Count > 0, [.. items]);
    }

    private FederationCatalog ReadUpdates(ComponentStatus standalone, CancellationToken ct)
    {
        if (updates.Current is { IsEnabled: true, Own: true } && updates.Store is { } store && updates.Fault.Length == 0)
        {
            try
            {
                return new FederationCatalog("updates", true, FederationUpdateCatalog.ReadReleases(store, ct),
                    ServicePort: updates.Current.Port > 0 ? updates.Current.Port : null, ServicePath: updates.Current.Path.Trim('/')) { LinkedOnly = store.LinkedOnly || store.HasDownloadToken };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "The client release catalog is unavailable");
            }
        }

        return new FederationCatalog("updates", RunningStandalone(standalone), []);
    }

    private FederationCatalog ReadSubscriptionService(string role, ComponentStatus standalone)
    {
        var settings = subscriptions.Current;
        if (!LocalSubscription())
        {
            return new FederationCatalog(role, RunningStandalone(standalone), []);
        }

        return new FederationCatalog(role, true,
            [new FederationCatalogItem("service", Port: settings.Separate && FederationCatalogContract.Port(settings.Port) ? settings.Port : null)]);
    }

    private bool LocalSubscription() => subscriptions.Current.IsEnabled && subscriptions.Fault.Length == 0;

    private static bool RunningStandalone(ComponentStatus status) =>
        status is { Installed: true, State: "running", Kind: "docker" or "package" };

    private async Task<ComponentCatalog> ComponentsAsync(CancellationToken ct)
    {
        try
        {
            return await components.ReadAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HostNetworkException or JsonException or IOException or HttpRequestException
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Standalone catalog availability could not be read");
            return ComponentCatalog.Empty;
        }
    }

    internal static bool Valid(FederationCatalog[]? catalogs) => FederationCatalogContract.Valid(catalogs);
}
