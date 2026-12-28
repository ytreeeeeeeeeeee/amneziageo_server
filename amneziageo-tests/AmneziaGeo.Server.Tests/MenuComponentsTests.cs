namespace AmneziaGeo.Server.Tests;

public sealed class MenuComponentsTests
{
    private const string Install =
        "role() { printf panel; }; kind() { printf package; }; need_docker() { :; }; " +
        "component_kind() { printf none; }; components_apply() { printf 'install %s\n' \"$*\"; }; " +
        "release_arch() { printf x64; }; given[license]=yes; given[go]=yes; ";

    [Theory]
    [InlineData("updates", "updates")]
    [InlineData("subscriptions", "subscriptions")]
    [InlineData("configs", "subscriptions")]
    [InlineData("subscriptions,updates", "updates subscriptions")]
    [InlineData("configs,updates", "updates subscriptions")]
    [InlineData("configs,subscriptions", "subscriptions")]
    [InlineData("configs,subscriptions,updates", "updates subscriptions")]
    [InlineData("proxy", "proxy")]
    [InlineData("updates,proxy,subscriptions", "updates subscriptions proxy")]
    public async Task InstallsEachSelectionInBothModes(string selection, string roles)
    {
        Skip.IfNot(OperatingSystem.IsLinux());

        foreach (var mode in new[] { "package", "docker" })
        {
            var (exit, told, _) = await MenuQuestionsTests.RunAsync(
                Install + $"given[role]=components; given[components]='{selection}'; given[kind]={mode}; install_host_run",
                string.Empty).ConfigureAwait(false);

            Assert.Equal(0, exit);
            Assert.Contains($"install {mode} stable {roles}\n", told, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task FullInstallationSelectsAllRoles()
    {
        Skip.IfNot(OperatingSystem.IsLinux());

        var (exit, told, _) = await MenuQuestionsTests.RunAsync(
            Install + "given[role]=full; given[components]=configs; install_host_run",
            string.Empty).ConfigureAwait(false);

        Assert.Equal(0, exit);
        Assert.Contains("install package stable updates subscriptions proxy\n", told, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SelectionRequiresAnExplicitSet()
    {
        Skip.IfNot(OperatingSystem.IsLinux());

        var (exit, told, _) = await MenuQuestionsTests.RunAsync(
            Install + "given[role]=components; install_host_run",
            string.Empty).ConfigureAwait(false);

        Assert.Equal(1, exit);
        Assert.DoesNotContain("install package stable", told, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OlderPanelMenuCannotReplaceComponentManagement()
    {
        Skip.IfNot(OperatingSystem.IsLinux());

        var (exit, told, _) = await MenuQuestionsTests.RunAsync(
            "self=$(mktemp); trap 'rm -f -- \"$self\"' EXIT; " +
            "printf '#!/bin/bash\\ncomponents_main() { :; }\\n' > \"$self\"; " +
            "kind() { printf docker; }; release_menu() { printf '#!/bin/bash\\n'; }; " +
            "refresh_self; grep -Fx 'components_main() { :; }' \"$self\"",
            string.Empty).ConfigureAwait(false);

        Assert.Equal(0, exit);
        Assert.Contains("components_main() { :; }", told, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("updates,updates")]
    [InlineData("unknown")]
    [InlineData("updates,")]
    [InlineData("updates,,configs")]
    [InlineData("all,configs")]
    public async Task RejectsInvalidSelectionBeforeApplying(string selection)
    {
        Skip.IfNot(OperatingSystem.IsLinux());

        var (exit, told, _) = await MenuQuestionsTests.RunAsync(
            Install + $"given[role]=components; given[components]='{selection}'; install_host_run",
            string.Empty).ConfigureAwait(false);

        Assert.Equal(1, exit);
        Assert.DoesNotContain("install package stable", told, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("package", 0, "install package stable subscriptions proxy")]
    [InlineData("docker", 1, "updates is already installed as docker")]
    public async Task PreservesInstalledRolesAndRejectsReplacingTheirBackend(string installed, int expected, string line)
    {
        Skip.IfNot(OperatingSystem.IsLinux());

        var (exit, told, said) = await MenuQuestionsTests.RunAsync(
            Install + $"component_kind() {{ if [ \"$1\" = updates ]; then printf {installed}; else printf none; fi; }}; " +
            "given[role]=full; install_host_run",
            string.Empty).ConfigureAwait(false);

        Assert.Equal(expected, exit);
        Assert.Contains(line, told + said, StringComparison.Ordinal);
        Assert.DoesNotContain("install package stable updates", told, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsInstalledRunningAndStoppedRolesAndMissingRoles()
    {
        Skip.IfNot(OperatingSystem.IsLinux());

        var (exit, told, _) = await MenuQuestionsTests.RunAsync(
            "updates_kind() { printf none; }; " +
            "component_kind() { if [ \"$1\" = subscriptions ]; then printf package; else printf docker; fi; }; " +
            "systemctl() { [ \"$1\" = is-active ] && [ \"$3\" = amneziageo-subscriptions ]; }; " +
            "docker() { case \"$3\" in *RestartPolicy*) printf no ;; *State.Status*) printf exited ;; esac; }; " +
            "components_main status --json",
            string.Empty).ConfigureAwait(false);

        Assert.Equal(0, exit);
        Assert.Equal(
            "{\"updates\":{\"installed\":false,\"kind\":\"none\",\"state\":\"not installed\",\"autostart\":false}," +
            "\"subscriptions\":{\"installed\":true,\"kind\":\"package\",\"state\":\"running\",\"autostart\":false}," +
            "\"configs\":{\"installed\":true,\"kind\":\"docker\",\"state\":\"stopped\",\"autostart\":false}," +
            "\"amnezia\":{\"installed\":true,\"kind\":\"docker\",\"state\":\"stopped\",\"autostart\":false}," +
            "\"proxy\":{\"installed\":true,\"kind\":\"docker\",\"state\":\"stopped\",\"autostart\":false}}\n",
            told);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task MenuShowsOnlyInstalledRolesWithTheirRuntimeState(bool updates, bool subscriptions, bool configs)
    {
        Skip.IfNot(OperatingSystem.IsLinux());

        foreach (var panel in new[] { "none", "package", "docker" })
        {
            var updatesKind = updates ? "package" : "none";
            var subscriptionsKind = subscriptions ? "docker" : "none";
            var configsKind = configs ? "package" : "none";
            var host = "need_root() { :; }; locate_compose() { :; }; status_block() { :; }; follow_release() { :; }; " +
                $"kind() {{ printf {panel}; }}; updates_kind() {{ printf {updatesKind}; }}; " +
                "component_kind() { case \"$1\" in updates) updates_kind ;; " +
                $"subscriptions) printf {subscriptionsKind} ;; configs) printf {configsKind} ;; esac; }}; " +
                "systemctl() { return 1; }; docker() { printf running; }; ";
            var (exit, told, _) = await MenuQuestionsTests.RunAsync(host + "main", "0\n").ConfigureAwait(false);

            Assert.Equal(0, exit);
            Assert.Contains(". Install", told, StringComparison.Ordinal);
            Assert.Equal(panel != "none", told.Contains(". DNS for Clients", StringComparison.Ordinal));
            Assert.Equal(updates, told.Contains(". Client Updates Service (stopped)", StringComparison.Ordinal));
            Assert.Equal(subscriptions, told.Contains(". Subscriptions Server (running)", StringComparison.Ordinal));
            Assert.Equal(configs, told.Contains(". Legacy Subscriptions (stopped)", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task InstalledRoleMenuStartsStopsAndRefreshesOnlyTheChosenRole()
    {
        Skip.IfNot(OperatingSystem.IsLinux());

        var command = "need_root() { :; }; locate_compose() { :; }; kind() { printf none; }; " +
            "component_kind() { if [ \"$1\" = configs ]; then printf docker; else printf none; fi; }; " +
            "fixture_state=exited; docker() { printf '%s' \"$fixture_state\"; }; " +
            "component_service() { printf 'service %s\n' \"$*\"; if [ \"$1\" = start ]; then fixture_state=running; else fixture_state=exited; fi; }; " +
            "component_logs() { printf 'logs %s\n' \"$*\"; }; main";
        var (exit, told, _) = await MenuQuestionsTests.RunAsync(command, "4\n1\n\n3\n\n2\n\n0\n0\n").ConfigureAwait(false);

        Assert.Equal(0, exit);
        Assert.Contains("state: stopped, docker", told, StringComparison.Ordinal);
        Assert.Contains("service start configs\n", told, StringComparison.Ordinal);
        Assert.Contains("state: running, docker", told, StringComparison.Ordinal);
        Assert.Contains("logs configs docker\n", told, StringComparison.Ordinal);
        Assert.Contains("service stop configs\n", told, StringComparison.Ordinal);
        Assert.EndsWith("Legacy Subscriptions (stopped)           │\n╚───────────────────────────────────────────────╝\n",
            told, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OlderComponentMenuCannotReplaceRoleNavigation()
    {
        Skip.IfNot(OperatingSystem.IsLinux());

        var script = """
            self=$(mktemp); trap 'rm -f -- "$self"' EXIT
            printf '#!/bin/bash\ncomponents_main() { :; }\ncomponent_management_menu() { :; }\n' > "$self"
            kind() { printf docker; }
            release_menu() { printf '#!/bin/bash\ncomponents_main() { :; }\n'; }
            refresh_self
            grep -Fx 'component_management_menu() { :; }' "$self"
            """;
        var (exit, told, _) = await MenuQuestionsTests.RunAsync(script, "").ConfigureAwait(false);

        Assert.Equal(0, exit);
        Assert.Contains("component_management_menu() { :; }", told, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("running", "running")]
    [InlineData("created", "stopped")]
    [InlineData("exited", "stopped")]
    [InlineData("dead", "stopped")]
    [InlineData("paused", "unknown")]
    [InlineData("restarting", "unknown")]
    [InlineData("unavailable", "unknown")]
    public async Task MenuKeepsDockerRolesInstalledWhenTheirRuntimeStateIsUnknown(string dockerState, string expected)
    {
        Skip.IfNot(OperatingSystem.IsLinux());

        var command = "updates_kind() { printf docker; }; " +
            "component_kind() { case \"$1\" in updates|configs) printf docker ;; *) printf none ;; esac; }; " +
            $"docker_state={dockerState}; " +
            "docker() { case \"$3\" in *State.Status*) [ \"$docker_state\" != unavailable ] || return 1; " +
            "printf '%s' \"$docker_state\" ;; *RestartPolicy*) printf no ;; esac; }; " +
            "components_main status --json; standalone_menu";
        var (exit, told, _) = await MenuQuestionsTests.RunAsync(command, "0\n").ConfigureAwait(false);

        Assert.Equal(0, exit);
        Assert.Contains($"\"configs\":{{\"installed\":true,\"kind\":\"docker\",\"state\":\"{expected}\",\"autostart\":false}}",
            told, StringComparison.Ordinal);
        Assert.Contains($"\"updates\":{{\"installed\":true,\"kind\":\"docker\",\"state\":\"{expected}\",\"autostart\":false}}",
            told, StringComparison.Ordinal);
        Assert.Contains($"Client Updates Service ({expected})", told, StringComparison.Ordinal);
        Assert.Contains($"Legacy Subscriptions ({expected})", told, StringComparison.Ordinal);
    }
}
