using System.Text.Json.Nodes;
using AmneziaGeo.Server.Api.Updates;
using AmneziaGeo.Server.Routing.Host;

namespace AmneziaGeo.Server.Api.Components;

internal sealed partial class ComponentRuntime
{
    private const string Command = "/usr/local/bin/amneziageo-server";
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(10);
    private readonly HostCommands _status = new(limit: TimeSpan.FromSeconds(8));
    private readonly HostCommands _change = new(limit: TimeSpan.FromSeconds(110));
    private readonly SemaphoreSlim _changes = new(1);
    private readonly string _socket;
    private readonly bool _container;
    private readonly bool _localOnly;
    private readonly LocalComponents _local;

    /// <summary>
    /// ctor
    /// </summary>
    public ComponentRuntime(UpdateOptions options, LocalComponents local)
        : this(options, local, Environment.GetEnvironmentVariable)
    {
    }

    /// <summary>
    /// ctor
    /// </summary>
    internal ComponentRuntime(UpdateOptions options, LocalComponents local, Func<string, string?> variable)
    {
        _local = local;
        _socket = options.Docker;
        _container = UpdateModes.Detect(AppContext.BaseDirectory, File.Exists, variable(UpdateModes.ContainerVariable)) == UpdateModes.Docker;
        _localOnly = _container && !string.IsNullOrEmpty(variable("AMNEZIAGEO_INSTANCE"));
    }

    internal bool EmbeddedProxy => _local.Roles.Proxy;

    public async Task<ComponentCatalog> ReadAsync(CancellationToken ct)
    {
        if (_localOnly)
        {
            return _local.Catalog;
        }

        if (!_container)
        {
            return (await HostAsync().ConfigureAwait(false)).WithLocal(_local.Catalog);
        }

        using var engine = new DockerEngine(_socket);
        var statuses = await Task.WhenAll(
            InspectAsync(engine, "updates", ct),
            InspectAsync(engine, "subscriptions", ct),
            InspectAsync(engine, "configs", ct),
            InspectAsync(engine, "proxy", ct)).ConfigureAwait(false);

        return new ComponentCatalog(statuses[0].Status, statuses[1].Status, statuses[2].Status) { Proxy = statuses[3].Status }
            .WithLocal(_local.Catalog);
    }

    public async Task<ComponentStatus> ChangeAsync(string role, bool run, CancellationToken ct, IServiceProvider? services = null)
    {
        await _changes.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (role == "proxy" && services is not null && _local.Roles.Proxy
                && (await ReadAsync(ct).ConfigureAwait(false)).Proxy.Kind == "local")
            {
                return await ChangeLocalAsync(role, _local.Roles with { ProxyPaused = !run }, services, ct, run)
                    .ConfigureAwait(false);
            }

            if (_localOnly)
            {
                return _local.Catalog.Of(role);
            }

            return _container
                ? await ChangeDockerAsync(role, run).ConfigureAwait(false)
                : await ChangeHostAsync(role, run).ConfigureAwait(false);
        }
        finally
        {
            _changes.Release();
        }
    }

    private async Task<ComponentCatalog> HostAsync()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists(Command))
        {
            return ComponentCatalog.Empty;
        }

        var answer = await _status.RunAsync(Command, ["components", "status", "--json"], null, CancellationToken.None)
            .ConfigureAwait(false);
        if (!answer.IsOk)
        {
            throw new HostNetworkException($"Component status returned {answer.Code}");
        }

        return ComponentCatalog.Parse(answer.Output);
    }

    private async Task<ComponentStatus> ChangeHostAsync(string role, bool run)
    {
        var status = (await HostAsync().ConfigureAwait(false)).WithLocal(_local.Catalog).Of(role);
        if (!status.Installed || status.Kind == "local" || status.State == Desired(run))
        {
            return status;
        }

        var answer = await _change.RunAsync(Command, ["components", run ? "start" : "stop", role], null, CancellationToken.None)
            .ConfigureAwait(false);
        if (!answer.IsOk)
        {
            throw new ComponentChangeException($"Component control returned {answer.Code}");
        }

        return (await HostAsync().ConfigureAwait(false)).WithLocal(_local.Catalog).Of(role);
    }

    private async Task<ComponentStatus> ChangeDockerAsync(string role, bool run)
    {
        using var engine = new DockerEngine(_socket);
        var held = await InspectAsync(engine, role, CancellationToken.None).ConfigureAwait(false);
        if (!held.Status.Installed && role == "subscriptions" && !_local.Roles.Subscriptions)
        {
            role = "configs";
            held = await InspectAsync(engine, role, CancellationToken.None).ConfigureAwait(false);
        }

        if (!held.Status.Installed)
        {
            return _local.Catalog.Of(role);
        }

        if (held.Status.State == Desired(run))
        {
            return held.Status;
        }

        try
        {
            if (run)
            {
                await engine.StartAsync(held.Id, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await engine.StopAsync(held.Id, StopLimit, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (InvalidOperationException ex)
        {
            throw new ComponentChangeException("Docker refused component control", ex);
        }

        return (await InspectAsync(engine, role, CancellationToken.None).ConfigureAwait(false)).Status;
    }

    private static async Task<(string Id, ComponentStatus Status)> InspectAsync(DockerEngine engine, string role, CancellationToken ct)
    {
        var name = "amneziageo-" + role;
        var container = await engine.HeldAsync(name, ct).ConfigureAwait(false);

        return DockerStatus(container, role);
    }

    internal static (string Id, ComponentStatus Status) DockerStatus(JsonNode? container, string role)
    {
        var name = "amneziageo-" + role;
        var labels = container?["Config"]?["Labels"];
        var id = DockerEngine.Text(container?["Id"]);
        if (DockerEngine.Text(container?["Name"]) != "/" + name
            || DockerEngine.Text(labels?["com.docker.compose.project"]) != name
            || DockerEngine.Text(labels?["com.docker.compose.service"]) != role
            || id.Length != 64 || !id.All(Uri.IsHexDigit))
        {
            return (string.Empty, ComponentStatus.Missing);
        }

        var state = DockerEngine.Text(container?["State"]?["Status"]) switch
        {
            "running" => "running",
            "created" or "exited" or "dead" => "stopped",
            _ => "unknown",
        };
        var policy = DockerEngine.Text(container?["HostConfig"]?["RestartPolicy"]?["Name"]);

        return (id, new ComponentStatus(true, "docker", state, policy is "always" or "unless-stopped" or "on-failure"));
    }

    public static string Desired(bool run) => run ? "running" : "stopped";
}

internal sealed class ComponentChangeException(string message, Exception? inner = null) : Exception(message, inner);
