using System.Net;
using System.Text.Json.Nodes;
using AmneziaGeo.Server.Api.Updates;

namespace AmneziaGeo.Server.Tests;

public sealed class DockerHandoverTests : IDisposable
{
    private const string CurrentBuild = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string OlderBuild = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Target = "registry/panel:legacy";
    private const string CurrentVersion = "2.0.2.0";
    private const string OlderVersion = "2.0.1.0";
    private const string OriginalEnvironment = "AMNEZIAGEO_TAG=2.0.2.0\nOTHER=kept\n";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ag-docker-handover-");

    private string Database => Path.Combine(_root.FullName, "server.db");
    private string Compose => Path.Combine(_root.FullName, ".env");

    [Fact]
    public async Task PanelsUpdatingToTheSameReleaseKeepSeparateHelpers()
    {
        var main = new DockerPlace("main", Target, "amneziageo-server", _root.FullName,
            ["compose.yaml"], "panel", _root.FullName, "/run/docker.sock");
        var office = main with { Project = "amneziageo-office", Container = "office" };
        var lab = main with { Project = "amneziageo-lab", Container = "lab" };
        var handover = new DockerHandover(Target, OlderVersion, CurrentVersion, _root.FullName, _root.FullName);
        var names = new HashSet<string>();
        var labels = new HashSet<string>();
        using var daemon = new Daemon(Database);
        using var engine = Engine(daemon);
        foreach (var place in new[] { main, office, lab })
        {
            Assert.True(names.Add(DockerUpdater.HelperName(place, handover)));
            var marker = Assert.Single(DockerUpdater.Spec(place, handover)["Labels"]!.AsObject());
            Assert.True(labels.Add(marker.Key));
            Assert.Equal(CurrentVersion, marker.Value!.GetValue<string>());

            await DockerUpdater.SweepAsync(engine, place, default).ConfigureAwait(false);

            Assert.Equal("?all=true&filters={\"label\":[\"" + marker.Key + "\"]}", daemon.ListQuery);
        }

        Assert.Contains("amneziageo-server-update-" + CurrentVersion, names);
        Assert.Contains(DockerUpdater.Mark, labels);
    }

    [Fact]
    public void RollbackRunsTheHelperFromTheCurrentImage()
    {
        var place = new DockerPlace("old", "registry/panel:2.0.2.0", "fixture", _root.FullName,
            ["compose.yaml"], "panel", _root.FullName, "/run/docker.sock");
        var handover = new DockerHandover(Target, CurrentVersion, OlderVersion, _root.FullName, _root.FullName,
            "snapshot", "docker:" + OlderBuild, CurrentBuild, "legacy");

        var spec = DockerUpdater.Spec(place, handover);
        var environment = spec["Env"]!.AsArray().Select(value => value!.GetValue<string>());

        Assert.Equal(CurrentBuild, spec["Image"]!.GetValue<string>());
        Assert.Contains("AMNEZIAGEO_UPDATE_IMAGE=" + Target, environment);
        Assert.Contains("AMNEZIAGEO_UPDATE_BACKUP_ID=snapshot", environment);
        Assert.Contains("AMNEZIAGEO_UPDATE_BACKUP_IDENTITY=docker:" + OlderBuild, environment);
        Assert.Contains("AMNEZIAGEO_UPDATE_COMPOSE_TAG=legacy", environment);
        Assert.Contains("AMNEZIAGEO_UPDATE_TAG=" + OlderVersion, environment);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task RollbackRestoresTheSelectedSnapshotAndRecoversIfTheTargetFails(bool healthy, bool tagChanged)
    {
        var chosen = Snapshot("chosen snapshot");
        Snapshot("other snapshot of the same image");
        File.WriteAllText(Database, "current database");
        File.WriteAllText(Compose, OriginalEnvironment);
        using var daemon = new Daemon(Database, healthy, tagChanged ? CurrentBuild : OlderBuild);
        using var engine = Engine(daemon);
        var success = healthy && !tagChanged;

        var result = await HandoverCommand.MoveAsync(engine, Rollback(chosen), default).ConfigureAwait(true);

        Assert.Equal(success ? 0 : 1, result);
        Assert.Equal(tagChanged ? null : "chosen snapshot", daemon.DatabaseAtNewStart);
        Assert.Equal(success ? "changed by target" : "final current database", File.ReadAllText(Database));
        Assert.Equal(success ? null : "final current database", daemon.DatabaseAtOldRestart);
        Assert.Equal(success ? "AMNEZIAGEO_TAG=legacy\nOTHER=kept\n" : OriginalEnvironment, File.ReadAllText(Compose));
        Assert.Equal(Target, daemon.CreatedFrom);
        Assert.Equal("chosen snapshot", File.ReadAllText(Path.Combine(chosen, "server.db")));
        var saved = ReleaseDatabases.Find(_root.FullName, "docker:" + CurrentBuild);
        Assert.NotNull(saved);
        Assert.Null(UpdateBackups.Find(_root.FullName, Path.GetFileName(saved))!.To);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RollbackRefusesAnInvalidSnapshotOrWrongImageBeforeItStopsTheCurrentContainer(bool wrongImage)
    {
        var chosen = Snapshot("chosen snapshot");
        File.WriteAllText(Database, "current database");
        File.WriteAllText(Compose, OriginalEnvironment);
        using var daemon = new Daemon(Database, targetBuild: wrongImage ? CurrentBuild : OlderBuild);
        using var engine = Engine(daemon);
        var move = Rollback(chosen);
        if (!wrongImage)
        {
            move = move with { BackupIdentity = "docker:" + CurrentBuild };
        }

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            HandoverCommand.MoveAsync(engine, move, default)).ConfigureAwait(true);

        Assert.Empty(daemon.Mutations);
        Assert.Equal("current database", File.ReadAllText(Database));
        Assert.Equal(OriginalEnvironment, File.ReadAllText(Compose));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyHealthyForwardUpdatesMarkTheBackupAsInstalled(bool healthy)
    {
        File.WriteAllText(Database, "current database");
        File.WriteAllText(Compose, OriginalEnvironment);
        using var daemon = new Daemon(Database, healthy);
        using var engine = Engine(daemon);
        const string next = "2.0.3.0";
        var move = new HandoverCommand.Handover("fixture", "panel", _root.FullName, "registry/panel:" + next,
            CurrentVersion, next, _root.FullName);

        var result = await HandoverCommand.MoveAsync(engine, move, default).ConfigureAwait(true);

        Assert.Equal(healthy ? 0 : 1, result);
        var saved = ReleaseDatabases.Find(_root.FullName, "docker:" + CurrentBuild);
        Assert.NotNull(saved);
        var backup = UpdateBackups.Find(_root.FullName, Path.GetFileName(saved));
        Assert.NotNull(backup);
        Assert.Equal(healthy ? CurrentVersion : null, backup.From);
        Assert.Equal(healthy ? next : null, backup.To);
    }

    private string Snapshot(string value)
    {
        File.WriteAllText(Database, value);
        return ReleaseDatabases.Save(_root.FullName, "docker:" + OlderBuild);
    }

    private HandoverCommand.Handover Rollback(string snapshot) =>
        new("fixture", "panel", _root.FullName, Target, CurrentVersion, OlderVersion, _root.FullName,
            Path.GetFileName(snapshot), "docker:" + OlderBuild, "legacy");

    private static DockerEngine Engine(Daemon daemon) =>
        new(new HttpClient(daemon, disposeHandler: false) { BaseAddress = new Uri("http://docker/") });

    public void Dispose() => _root.Delete(recursive: true);

    private sealed class Daemon(
        string database,
        bool healthy = true,
        string createdBuild = OlderBuild,
        string targetBuild = OlderBuild) : HttpMessageHandler
    {
        public List<string> Mutations { get; } = [];
        public string? ListQuery { get; private set; }
        public string? CreatedFrom { get; private set; }
        public string? DatabaseAtOldRestart { get; private set; }
        public string? DatabaseAtNewStart { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
            if (request.Method != HttpMethod.Get)
            {
                Mutations.Add(path);
            }

            var result = default(JsonNode);
            switch (path)
            {
                case "/containers/json":
                    ListQuery = Uri.UnescapeDataString(request.RequestUri.Query);
                    result = new JsonArray(new JsonObject { ["Id"] = "old" });
                    break;
                case "/containers/panel-" + CurrentVersion + "/json":
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                case "/containers/old/json":
                    result = new JsonObject
                    {
                        ["Name"] = "/panel",
                        ["Image"] = CurrentBuild,
                        ["Config"] = new JsonObject { ["Image"] = "registry/panel:" + CurrentVersion },
                        ["HostConfig"] = new JsonObject { ["NetworkMode"] = "host" },
                    };
                    break;
                case "/images/" + CurrentBuild + "/json":
                    result = new JsonObject { ["Id"] = CurrentBuild, ["Config"] = new JsonObject() };
                    break;
                case "/images/" + Target + "/json":
                    result = new JsonObject { ["Id"] = targetBuild };
                    break;
                case "/containers/old/stop":
                    File.WriteAllText(database, "final current database");
                    break;
                case "/containers/create":
                    var spec = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct).ConfigureAwait(false));
                    CreatedFrom = spec?["Image"]?.GetValue<string>();
                    result = new JsonObject { ["Id"] = "new" };
                    break;
                case "/containers/new/start":
                    DatabaseAtNewStart = File.ReadAllText(database);
                    File.WriteAllText(database, "changed by target");
                    break;
                case "/containers/new/json":
                    result = new JsonObject
                    {
                        ["Image"] = createdBuild,
                        ["State"] = new JsonObject
                        {
                            ["Health"] = new JsonObject { ["Status"] = healthy ? "healthy" : "unhealthy" },
                        },
                    };
                    break;
                case "/containers/old/start":
                    DatabaseAtOldRestart = File.ReadAllText(database);
                    break;
                case "/containers/old":
                case "/containers/old/rename":
                case "/containers/new":
                case "/containers/new/logs":
                case "/containers/new/stop":
                    break;
                default:
                    throw new InvalidOperationException($"unexpected Docker request {request.Method} {path}");
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(result?.ToJsonString() ?? string.Empty),
            };
        }
    }
}
