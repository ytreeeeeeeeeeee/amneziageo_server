using System.Net;
using System.Text.Json;
using AmneziaGeo.Server.Cli;
using AmneziaGeo.Server.Cli.Commands;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace AmneziaGeo.Server.Tests;

[Collection(Utility)]
public sealed class PanelCommandTests : IDisposable
{
    /// <summary>
    /// The collection of the tests that move the signing key of the utility, so they run one after another.
    /// </summary>
    public const string Utility = "the console utility";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("amneziageo-panel-");

    public PanelCommandTests()
    {
        Environment.SetEnvironmentVariable(Context.KeyVariable, Path.Combine(_folder.FullName, "signing.pem"));
    }

    private string Database => Path.Combine(_folder.FullName, "server.db");

    public void Dispose()
    {
        _folder.Delete(recursive: true);
    }

    [Fact]
    public async Task AChangeBeforeTheFirstStartLeavesThePanelOnTheLoopbackUnderAFreshPath()
    {
        Assert.Equal(0, await SetTestChannelAsync().ConfigureAwait(false));

        var held = PanelStore.Held(Database);

        Assert.NotNull(held);
        Assert.Equal(["127.0.0.1"], held.Listen);
        Assert.Equal(8443, held.Port);
        Assert.Matches("^[a-z0-9]{16}$", held.Path);
    }

    [Fact]
    public async Task AChangeBeforeTheFirstStartChangesOnlyWhatItNames()
    {
        Assert.Equal(0, await Run("panel", "set", "--port", "9443"));
        var first = PanelStore.Held(Database);
        Assert.Equal(0, await SetTestChannelAsync().ConfigureAwait(false));
        var second = PanelStore.Held(Database);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(["127.0.0.1"], second.Listen);
        Assert.Equal(9443, second.Port);
        Assert.Equal(first.Path, second.Path);
    }

    [Fact]
    public async Task ThePathReadBeforeTheFirstStartIsTheOneThePanelStartsUnder()
    {
        Assert.Equal(0, await Run("panel", "get", "path"));
        var first = PanelStore.Held(Database);
        Assert.Equal(0, await Run("panel", "get", "path"));
        var second = PanelStore.Held(Database);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Matches("^[a-z0-9]{16}$", first.Path);
        Assert.Equal(first.Path, second.Path);
    }

    [Fact]
    public async Task APanelAtTheRootWrittenWithASlashTakesAChange()
    {
        using (var context = Context.Open(Database))
        {
            await context.Panel.SeedAsync(PanelDefaults.Settings with { Listen = ["127.0.0.1"], Path = "/" }, CancellationToken.None);
        }

        Assert.Equal(0, await SetTestChannelAsync().ConfigureAwait(false));
        Assert.Equal("/", PanelStore.Held(Database)?.Prefix);
    }

    private async Task<int> SetTestChannelAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        var received = new TaskCompletionSource<(string? Path, string? Channel)>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Run(async context =>
        {
            var request = context.Request;
            var payload = await request.ReadFromJsonAsync<JsonElement>(context.RequestAborted).ConfigureAwait(false);
            if (!HttpMethods.IsPut(request.Method) || !payload.TryGetProperty("channel", out var channel))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            received.TrySetResult((request.Path.Value, channel.GetString()));
            await context.Response.WriteAsJsonAsync(payload, context.RequestAborted).ConfigureAwait(false);
        });

        var ct = TestContext.Current.CancellationToken;
        await app.StartAsync(ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(_folder.FullName, "health"), app.Urls.Single(), ct).ConfigureAwait(false);
        var code = await Run("panel", "set", "--channel", "test").ConfigureAwait(false);
        var target = await received.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        Assert.Equal("test", target.Channel);
        Assert.Equal(PanelStore.Held(Database)?.Prefix + "api/update/channel", target.Path);
        return code;
    }

    private async Task<int> Run(params string[] words)
    {
        using var context = Context.Open(Database);

        return await PanelCommands.RunAsync(context, new Arguments(words), CancellationToken.None);
    }
}
