namespace AmneziaGeo.Server.Tests;

public sealed class MenuRestoreTests
{
    [Theory]
    [InlineData("package", true, true)]
    [InlineData("docker", true, true)]
    [InlineData("docker", true, false)]
    [InlineData("container", true, true)]
    [InlineData("package", false, true)]
    [InlineData("docker", false, true)]
    public async Task ValidatesTheStagedCopyBeforeRestoring(string kind, bool accept, bool stopSucceeded)
    {
        Skip.IfNot(OperatingSystem.IsLinux());
        using var folder = new MenuDockerTests.Folder();
        var backup = folder.Write("input copy.db", "backup");
        var database = folder.Write("server.db", "live");
        var (exit, told, error) = await MenuQuestionsTests.RunAsync(
            $"target='{folder.Path}'; original='{backup}'; kind() {{ printf '%s' {kind}; }}; data_dir() {{ printf '%s' \"$target\"; }}; " +
            "cli() { if [ \"$1 $2\" = 'backup check' ]; then " +
            "[ \"${4:-}\" = --restore ] || return 10; " +
            "if [ \"$(kind)\" = docker ]; then folder=/var/lib/amneziageo-server; else folder=$target; fi; " +
            "[[ \"$3\" = \"$folder\"/.amneziageo-restore.* ]] && [ \"$(cat \"$target/${3##*/}\")\" = backup ] || return 11; " +
            "printf changed > \"$original\"; " +
            (accept ? "echo ok; " : "echo 'missing TLS material'; return 1; ") +
            $"fi; }}; stop_panel() {{ echo stopped; return {(stopSucceeded ? 0 : 1)}; }}; " +
            "fit_host() { :; }; start_panel() { :; }; show_address() { :; }; " +
            "restore_copy \"$original\"",
            "").ConfigureAwait(true);

        var restore = accept && stopSucceeded;
        Assert.Equal(restore ? 0 : 1, exit);
        Assert.Equal(restore ? "backup" : "live", File.ReadAllText(database));
        Assert.Equal("changed", File.ReadAllText(backup));
        Assert.Empty(Directory.GetFiles(folder.Path, ".amneziageo-restore.*"));
        Assert.Equal(accept, told.Contains("stopped", StringComparison.Ordinal));
        Assert.Equal(!accept, error.Contains("missing TLS material", StringComparison.Ordinal));
    }
}
