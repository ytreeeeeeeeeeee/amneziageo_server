using AmneziaGeo.Server.Api.ClientUpdates;
using AmneziaGeo.Server.Api.Configs;
using AmneziaGeo.Server.Api.Firewall;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Firewall;

namespace AmneziaGeo.Server.Api.Components;

internal sealed partial class ComponentRuntime
{
    internal async Task<ComponentStatus> InstallAsync(string role, bool installed, IServiceProvider services, CancellationToken ct)
    {
        await _changes.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = (await ReadAsync(ct).ConfigureAwait(false)).Of(role);
            if (current.Kind is "package" or "docker")
            {
                throw new ComponentChangeException("A standalone installation manages this role");
            }

            if (current.Installed == installed)
            {
                return current;
            }

            return await ChangeLocalAsync(role, _local.Roles.With(role, installed), services, ct).ConfigureAwait(false);
        }
        finally
        {
            _changes.Release();
        }
    }

    private async Task<ComponentStatus> ChangeLocalAsync(string role, LocalRoles after, IServiceProvider services,
        CancellationToken ct, bool? runProxy = null)
    {
        var before = _local.Roles;
        if (runProxy is { } requested && before.ProxyActive == requested && _local.Catalog.Proxy.State == Desired(requested))
        {
            return _local.Catalog.Proxy;
        }

        if (runProxy == true)
        {
            var proxies = await services.GetRequiredService<TransportProxyStore>().ListAsync(ct).ConfigureAwait(false);
            if (!proxies.Any(proxy => proxy.Hosted && proxy.IsEnabled))
            {
                throw new ComponentChangeException("No enabled local proxy");
            }
        }

        var savedUpdates = role == "updates"
            ? await services.GetRequiredService<ClientUpdateStore>().ReadAsync(ct).ConfigureAwait(false)
            : null;
        var vpnRunning = services.GetRequiredService<EndpointRuntime>().Running;
        var firewall = services.GetRequiredService<FirewallApplier>();
        var plan = await firewall.PlanAsync(ct).ConfigureAwait(false);
        var stopping = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        var changedPlan = default(FirewallPlan);
        ct.ThrowIfCancellationRequested();
        try
        {
            _local.Set(after, savedUpdates);
            await ApplyAsync(services, role, after.Amnezia, savedUpdates, stopping).ConfigureAwait(false);
            changedPlan = await firewall.PlanAsync(stopping).ConfigureAwait(false);
            var result = await firewall.SettleAsync(plan, stopping).ConfigureAwait(false);
            if (!result.IsDone)
            {
                throw new ComponentChangeException("The firewall refused the new ports");
            }

            if (runProxy is { } run)
            {
                await services.GetRequiredService<ServiceWatch>().CheckAsync(stopping, fresh: true).ConfigureAwait(false);
                if (_local.Catalog.Proxy.State != Desired(run))
                {
                    throw new ComponentChangeException("The proxy did not reach the requested state");
                }
            }

            _local.Save(after);
        }
        catch (Exception ex)
        {
            var log = services.GetRequiredService<ILogger<ComponentRuntime>>();
            log.LogWarning(ex, "Local component {Role} could not be changed", role);
            _local.Set(before, savedUpdates);
            try
            {
                await ApplyAsync(services, role, vpnRunning, savedUpdates, stopping).ConfigureAwait(false);
                await firewall.SettleAsync(changedPlan, stopping).ConfigureAwait(false);
            }
            catch (Exception rollback)
            {
                log.LogError(rollback, "Failed to restore component {Role}", role);
            }

            _ = services.GetService<ServiceChanges>()?.Request(ServiceChanges.Installation);
            throw new ComponentChangeException("Local component change failed", ex);
        }

        return _local.Catalog.Of(role);
    }

    private static async Task ApplyAsync(IServiceProvider services, string role, bool vpnRunning,
        ClientUpdateSettings? savedUpdates, CancellationToken ct)
    {
        if (role == "amnezia")
        {
            var status = await services.GetRequiredService<AwgLifecycle>().SetAsync(vpnRunning,
                services.GetRequiredService<ConfigStore>(), services.GetRequiredService<ClientStore>(),
                services, ct, ct).ConfigureAwait(false);
            if (!status.Settled || status.Running != vpnRunning)
            {
                throw new ComponentChangeException("The VPN interfaces did not reach the requested state");
            }

            await services.GetRequiredService<ServiceServer>().SettleAsync(ct).ConfigureAwait(false);
            return;
        }

        var endpoints = services.GetRequiredService<ServiceServer>();
        var subscriptions = services.GetRequiredService<SubscriptionServer>();
        var releases = services.GetRequiredService<ClientUpdateServer>();
        if (role == "proxy")
        {
            await releases.ReleaseSharedAsync(ct).ConfigureAwait(false);
            await endpoints.PrepareUdpAsync(ct).ConfigureAwait(false);
            await endpoints.SettleAsync(ct).ConfigureAwait(false);
            Check(await releases.ApplyAsync(services.GetRequiredService<ClientUpdateState>().Current, ct).ConfigureAwait(false));
            if (services.GetRequiredService<FrontOptions>().Enabled && endpoints.Faults.Keys.Any(key => key < 0))
            {
                throw new ComponentChangeException("The proxy could not be started");
            }

            return;
        }

        if (role == "subscriptions")
        {
            var saved = await services.GetRequiredService<SubscriptionStore>().ReadAsync(ct).ConfigureAwait(false);
            Check(await subscriptions.ApplyAsync(saved, ct).ConfigureAwait(false));
        }
        else if (savedUpdates is not null)
        {
            Check(await releases.ApplyAsync(savedUpdates, ct).ConfigureAwait(false));
        }

        await endpoints.SettleAsync(ct).ConfigureAwait(false);
    }

    private static void Check(string error)
    {
        if (error.Length > 0)
        {
            throw new ComponentChangeException(error);
        }
    }
}
