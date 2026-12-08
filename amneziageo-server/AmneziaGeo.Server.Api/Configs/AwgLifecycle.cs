using System.Net.Sockets;
using AmneziaGeo.Server.Api.Clients;
using AmneziaGeo.Server.Api.Dns;
using AmneziaGeo.Server.Api.Rules;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Host;

namespace AmneziaGeo.Server.Api.Configs;

/// <summary>
/// Starts and stops the VPN interfaces managed by the panel.
/// </summary>
public sealed class AwgLifecycle(
    EndpointRuntime runtime,
    EndpointKeeper keeper,
    IHostNetwork network,
    ILogger<AwgLifecycle> logger)
{
    public async Task<EndpointRuntimeStatus> ReadAsync(ConfigStore configs, CancellationToken ct)
    {
        var state = runtime.Status;
        if (!state.Settled)
        {
            return state;
        }

        var saved = await configs.ListAsync(ct).ConfigureAwait(false);
        var matches = Matches(state.Running, saved);
        var current = runtime.Status;

        return ReferenceEquals(state, current) ? state with { Settled = matches } : current;
    }

    public async Task<EndpointRuntimeStatus> SetAsync(
        bool running,
        ConfigStore configs,
        ClientStore clients,
        IServiceProvider services,
        CancellationToken request,
        CancellationToken stopping)
    {
        using var hold = await keeper.HoldAsync(request).ConfigureAwait(false);
        var saved = await configs.ListAsync(request).ConfigureAwait(false);
        var state = runtime.Status;
        if (state.Running == running && state.Settled && Matches(running, saved))
        {
            return state;
        }

        var peers = await clients.ListAsync(request).ConfigureAwait(false);
        var endpoints = services.GetService<ServiceServer>();

        if (!running && services.GetService<ClientMeter>() is { } meter)
        {
            await meter.MeasureAsync(request).ConfigureAwait(false);
        }

        request.ThrowIfCancellationRequested();
        runtime.Begin(running);

        var prepared = !running || await PrepareAsync(endpoints, stopping).ConfigureAwait(false);
        var done = prepared && await ApplyAsync(saved, peers, stopping).ConfigureAwait(false);
        if (!running)
        {
            done &= await PrepareAsync(endpoints, stopping).ConfigureAwait(false);
        }

        if (services.GetService<RouteApplier>() is { } routes)
        {
            await routes.SettleAsync(stopping).ConfigureAwait(false);
        }

        if (services.GetService<DnsHost>() is { } resolver)
        {
            await resolver.RebindAsync(stopping).ConfigureAwait(false);
        }

        runtime.Complete(done && Matches(running, saved));
        if (services.GetService<ServiceWatch>() is { } watch)
        {
            try
            {
                await watch.CheckAsync(stopping).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                logger.LogWarning(ex, "The VPN service status was not refreshed");
            }
        }

        return runtime.Status;
    }

    private bool Matches(bool running, IReadOnlyList<ServerConfig> configs) =>
        configs.All(config => running && config.IsEnabled ? network.IsUp(config.Name) : !network.HasLink(config.Name));

    private async Task<bool> ApplyAsync(
        IReadOnlyList<ServerConfig> configs,
        IReadOnlyList<TunnelClient> peers,
        CancellationToken ct)
    {
        var applied = await keeper.SyncAsync(configs, peers, ct, requireClients: true).ConfigureAwait(false);
        foreach (var refused in applied.Where(one => !one.IsDone))
        {
            logger.LogWarning("The host refused {Endpoint}: {Reason}", refused.Name, refused.Message);
        }

        return applied.All(one => one.IsDone);
    }

    private async Task<bool> PrepareAsync(ServiceServer? services, CancellationToken ct)
    {
        if (services is null)
        {
            return true;
        }

        try
        {
            await services.PrepareUdpAsync(ct).ConfigureAwait(false);

            return true;
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The shared UDP listeners could not be applied");

            return false;
        }
    }
}
