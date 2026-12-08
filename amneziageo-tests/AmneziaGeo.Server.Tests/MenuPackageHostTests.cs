namespace AmneziaGeo.Server.Tests;

public sealed class MenuPackageHostTests
{
    [Theory]
    [InlineData("package", "2.31", 0, 1, "requires glibc 2.34 or newer (found 2.31)")]
    [InlineData("package", "2.33", 0, 1, "requires glibc 2.34 or newer (found 2.33)")]
    [InlineData("package", "2.34", 0, 20, "")]
    [InlineData("package", "2.35", 1, 1, "nftables cannot validate the panel package's routing rules")]
    [InlineData("docker", "2.31", 1, 20, "")]
    public async Task ThePackageChecksHostCompatibilityBeforeTheRemainingQuestions(
        string kind, string libc, int nftExit, int expectedExit, string expectedError)
    {
        Skip.IfNot(OperatingSystem.IsLinux());
        using var folder = new MenuDockerTests.Folder();
        var (exit, told, error) = await MenuQuestionsTests.RunAsync(
            $"given[kind]={kind}; given[license]=yes; given[docker_dir]='{folder.Path}/compose'; given[host_menu]=yes; seen[docker]=; " +
            $"getconf() {{ printf 'glibc {libc}\\n'; }}; " +
            "nft() { if [ \"$1\" = --version ]; then echo nftables v0.9.3; return 0; fi; " +
            "[ \"$*\" = '--check --file -' ] && grep -q 'priority mangle' || return 2; " +
            $"return {nftExit}; }}; " +
            "need_docker() { :; }; ask_shortcut() { echo remaining-questions; exit 20; }; ask_installation",
            "").ConfigureAwait(true);

        Assert.Equal(expectedExit, exit);
        Assert.Equal(expectedExit == 20, told.Contains("remaining-questions", StringComparison.Ordinal));
        if (expectedError.Length > 0)
        {
            Assert.Contains(expectedError, error, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(error);
        }
    }

    [Fact]
    public async Task ANewlyInstalledFirewallIsCheckedBeforeConfiguringTheHost()
    {
        Skip.IfNot(OperatingSystem.IsLinux());
        var (exit, told, error) = await MenuQuestionsTests.RunAsync(
            "given[kind]=package; " +
            "apt-get() { if [ \"$1\" = install ]; then nft() { [ \"$1\" = --version ] && echo nftables v0.9.3; }; fi; }; " +
            "module_loaded() { echo unexpected-module; exit 20; }; prepare_host",
            "").ConfigureAwait(true);

        Assert.Equal(1, exit);
        Assert.DoesNotContain("unexpected-module", told, StringComparison.Ordinal);
        Assert.Contains("nftables cannot validate the panel package's routing rules", error, StringComparison.Ordinal);
    }
}
