using AmneziaGeo.Server.Api.ClientUpdates;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Api.Updates;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Api.Components;

/// <summary>
/// Reports components hosted by the panel.
/// </summary>
public sealed class LocalComponents(
    IServiceScopeFactory scopes, PanelHealth health, ClientUpdateState updates, ILogger<LocalComponents> logger,
    string? dataDirectory = null)
{
    internal const string FileName = "local-components";

    private readonly string _file = Path.Combine(dataDirectory ?? DataDirectory(health), FileName);
    private volatile ComponentCatalog _catalog = ComponentCatalog.Empty;
    private ComponentCatalog? _published;
    private readonly string _manifest = Path.Combine(dataDirectory ?? DataDirectory(health), "installed-roles.json");
    private readonly object _publish = new();
    private volatile LocalRoles _roles = new(true, true, true, true);
    private EndpointRuntime? _vpn;
    private FrontOptions? _proxy;

    internal LocalRoles Roles => _roles;

    internal ComponentCatalog Catalog
    {
        get
        {
            var status = _vpn?.Status;
            var state = status is not { Settled: true } ? "unknown" : status.Running ? "running" : "stopped";
            return _catalog with { Amnezia = Roles.Amnezia ? Embedded(state) : ComponentStatus.Missing };
        }
    }

    internal async Task LoadAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var legacy = await services.GetRequiredService<PanelStore>().HasLocalComponentsAsync(ct).ConfigureAwait(false);
        _vpn = services.GetRequiredService<EndpointRuntime>();
        _proxy = services.GetRequiredService<FrontOptions>();
        var subscriptions = await services.GetRequiredService<SubscriptionStore>().ReadAsync(ct).ConfigureAwait(false);
        var releases = await services.GetRequiredService<ClientUpdateStore>().ReadAsync(ct).ConfigureAwait(false);
        var defaults = new LocalRoles(true, _proxy.Enabled, legacy || subscriptions.IsEnabled, legacy || releases.IsEnabled);
        Set(LocalRoles.Read(_manifest, defaults), releases);
        if (!Roles.Amnezia && _vpn.Running)
        {
            _vpn.Begin(false);
        }
    }

    internal void Save(LocalRoles roles) => roles.Write(_manifest);

    internal void Set(LocalRoles roles, ClientUpdateSettings? releases = null)
    {
        lock (_publish)
        {
            _roles = roles;
            if (_proxy is not null)
            {
                _proxy.Enabled = roles.ProxyActive;
            }

            Publish(ServicesReport.None, releases ?? updates.Current);
        }
    }

    internal bool Watch(ServicesReport report)
    {
        lock (_publish)
        {
            if (!ReferenceEquals(report.Installation, _roles))
            {
                return false;
            }

            Publish(report, updates.Current);
            return true;
        }
    }

    private void Publish(ServicesReport report, ClientUpdateSettings releases)
    {
        var subscription = Roles.Subscriptions ? Status(report, ServiceChecks.Subscription) : ComponentStatus.Missing;
        var update = !Roles.Updates ? ComponentStatus.Missing :
            releases.IsEnabled && releases.Own ? Status(report, ServiceChecks.Updates) : Embedded("stopped");
        var catalog = new ComponentCatalog(update, subscription, subscription)
        {
            Proxy = !Roles.Proxy ? ComponentStatus.Missing :
                Roles.ProxyPaused ? Embedded("stopped") : Status(report, ServiceChecks.Proxy),
        };
        _catalog = catalog;
        catalog = Catalog;
        if (_published == catalog)
        {
            return;
        }

        var next = _file + "." + Path.GetRandomFileName();
        try
        {
            using (var writer = new StreamWriter(new FileStream(next, FileMode.CreateNew)))
            {
                if (Roles.Amnezia)
                {
                    writer.WriteLine("amnezia " + Catalog.Amnezia.State);
                }

                if (catalog.Proxy.Installed)
                {
                    writer.WriteLine("proxy " + catalog.Proxy.State);
                }

                if (catalog.Updates.Installed)
                {
                    writer.WriteLine("updates " + catalog.Updates.State);
                }

                if (catalog.Subscriptions.Installed)
                {
                    writer.WriteLine("subscriptions " + catalog.Subscriptions.State);
                    writer.WriteLine("configs " + catalog.Configs.State);
                }
            }

            File.Move(next, _file, overwrite: true);
            _published = catalog;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Local component status could not be written to {File}", _file);
        }
        finally
        {
            try
            {
                File.Delete(next);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Local component status staging file could not be removed from {File}", next);
            }
        }
    }

    internal static ComponentStatus Embedded(string state) => new(true, "local", state, false);

    private static ComponentStatus Status(ServicesReport report, string kind)
    {
        if (report.Checked is null)
        {
            return Embedded("unknown");
        }

        var services = report.Services.Where(one => one.Kind == kind);
        if (services.Any(one => one.Works))
        {
            return Embedded("running");
        }

        return Embedded(services.Any() ? "unknown" : "stopped");
    }

    private static string DataDirectory(PanelHealth health)
    {
        if (Environment.GetEnvironmentVariable("AMNEZIAGEO_DATA") is { Length: > 0 } directory)
        {
            return directory;
        }

        var mode = UpdateModes.Detect(AppContext.BaseDirectory, File.Exists,
            Environment.GetEnvironmentVariable(UpdateModes.ContainerVariable));

        return mode == UpdateModes.Manual ? Path.GetDirectoryName(health.File) ?? "." : "/var/lib/amneziageo-server";
    }
}
