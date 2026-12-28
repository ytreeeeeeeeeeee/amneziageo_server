using System.Text.Json;
using System.Text.Json.Nodes;
using AmneziaGeo.Server.Api.Components;

namespace AmneziaGeo.Server.Tests;

public sealed class ComponentRuntimeTests
{
    private const string StoppedPackage = """{"installed":true,"kind":"package","state":"stopped","autostart":false}""";
    private const string RunningDocker = """{"installed":true,"kind":"docker","state":"running","autostart":true}""";
    private const string Missing = """{"installed":false,"kind":"none","state":"not installed","autostart":false}""";

    [Fact]
    public void ReadsInstalledComponentsIndependentlyOfTheirRunningState()
    {
        var catalog = ComponentCatalog.Parse($$"""{"updates":{{StoppedPackage}},"subscriptions":{{RunningDocker}},"configs":{{Missing}}}""");

        Assert.Equal(new ComponentStatus(true, "package", "stopped", false), catalog.Updates);
        Assert.Equal(new ComponentStatus(true, "docker", "running", true), catalog.Subscriptions);
        Assert.Equal(ComponentStatus.Missing, catalog.Configs);
    }

    [Fact]
    public void PreservesAnIndependentRoleAndUsesThePanelForTheOthers()
    {
        var local = new ComponentCatalog(
            LocalComponents.Embedded("running"), LocalComponents.Embedded("stopped"), LocalComponents.Embedded("stopped"));
        var standalone = new ComponentStatus(true, "package", "stopped", false);
        var detected = ComponentCatalog.Empty with { Updates = standalone };

        var catalog = detected.WithLocal(local);

        Assert.Equal(standalone, catalog.Updates);
        Assert.Equal(local.Subscriptions, catalog.Subscriptions);
        Assert.Equal(local.Configs, catalog.Configs);
        Assert.Equal(ComponentCatalog.Empty, local.WithLocal(ComponentCatalog.Empty));
    }

    [Fact]
    public void UsesLegacyListenerOnlyWhenSubscriptionsAreMissing()
    {
        var legacy = new ComponentStatus(true, "docker", "stopped", true);
        var local = LocalComponents.Embedded("running");
        var catalog = ComponentCatalog.Empty with { Configs = legacy };
        Assert.Equal(legacy, catalog.WithLocal(ComponentCatalog.Empty).Subscriptions);
        Assert.Equal(local, catalog.WithLocal(ComponentCatalog.Empty with { Subscriptions = local }).Subscriptions);
        Assert.Equal(legacy, catalog.WithLocal(ComponentCatalog.Empty with { Subscriptions = local }).Configs);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("legacy menu")]
    [InlineData("""{"updates":null,"subscriptions":null,"configs":null}""")]
    public void RejectsUnknownCatalogs(string text)
    {
        Assert.Throws<JsonException>(() => ComponentCatalog.Parse(text));
    }

    [Theory]
    [InlineData("created", "no", "stopped", false)]
    [InlineData("exited", "always", "stopped", true)]
    [InlineData("running", "unless-stopped", "running", true)]
    [InlineData("restarting", "on-failure", "unknown", true)]
    public void ReportsActualContainerState(string status, string policy, string state, bool autostart)
    {
        var (id, component) = ComponentRuntime.DockerStatus(Container(status, policy), "configs");

        Assert.Equal(new string('a', 64), id);
        Assert.Equal(new ComponentStatus(true, "docker", state, autostart), component);
    }

    [Theory]
    [InlineData("Name")]
    [InlineData("Id")]
    [InlineData("com.docker.compose.project")]
    [InlineData("com.docker.compose.service")]
    public void IgnoresContainersOutsideTheCanonicalRole(string field)
    {
        var container = Container("running", "always");
        var target = field.StartsWith("com.", StringComparison.Ordinal) ? container["Config"]!["Labels"]! : container;
        target[field] = "unrelated";

        Assert.Equal((string.Empty, ComponentStatus.Missing), ComponentRuntime.DockerStatus(container, "configs"));
        Assert.Equal((string.Empty, ComponentStatus.Missing), ComponentRuntime.DockerStatus(null, "configs"));
    }

    private static JsonObject Container(string status, string policy) => new()
    {
        ["Id"] = new string('a', 64),
        ["Name"] = "/amneziageo-configs",
        ["Config"] = new JsonObject
        {
            ["Labels"] = new JsonObject
            {
                ["com.docker.compose.project"] = "amneziageo-configs",
                ["com.docker.compose.service"] = "configs",
            },
        },
        ["State"] = new JsonObject { ["Status"] = status },
        ["HostConfig"] = new JsonObject { ["RestartPolicy"] = new JsonObject { ["Name"] = policy } },
    };
}
