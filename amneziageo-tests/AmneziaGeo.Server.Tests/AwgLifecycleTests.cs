using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using AmneziaGeo.Server.Api.Clients;
using AmneziaGeo.Server.Api.Configs;
using AmneziaGeo.Server.Api.Proxies;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Udp;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AmneziaGeo.Server.Tests;

public sealed class AwgLifecycleTests
{
    private const string Control = "/api/panel/awg";

    [Fact]
    public async Task StopSurvivesApplyAndPanelRestartAndStartRestoresOnlyEnabledInterfacesAndPeers()
    {
        using var bench = new Bench();
        var directory = Directory.CreateTempSubdirectory("ag914-");
        try
        {
            var marker = Path.Combine(directory.FullName, "awg-stopped");
            var first = await AddAsync(bench, "awg914a", "10.91.1.1/24").ConfigureAwait(false);
            var second = await AddAsync(bench, "awg914b", "10.91.2.1/24").ConfigureAwait(false);
            var disabled = await AddAsync(bench, "awg914c", "10.91.3.1/24", false).ConfigureAwait(false);
            var peer = await AddPeerAsync(bench, first.Id, "first", "10.91.1.2/32").ConfigureAwait(false);
            var other = await AddPeerAsync(bench, second.Id, "second", "10.91.2.2/32").ConfigureAwait(false);
            var off = await AddPeerAsync(bench, first.Id, "off", "10.91.1.3/32", false).ConfigureAwait(false);
            var unstarted = await AddPeerAsync(bench, disabled.Id, "unstarted", "10.91.3.2/32").ConfigureAwait(false);
            var network = new Ledger();
            var kernel = new Kernel();

            await using (var app = await AppAsync(bench, marker, network, kernel).ConfigureAwait(false))
            {
                await BootAsync(app).ConfigureAwait(false);
                using var api = Api(app);
                Assert.Equal(new State(true, true), await ReadAsync(api).ConfigureAwait(false));
                Assert.True(network.IsUp(first.Name));
                Assert.True(network.IsUp(second.Name));
                Assert.False(network.HasLink(disabled.Name));
                network.Links.Add("unmanaged");
                kernel.Updates.Clear();

                Assert.Equal(new State(false, true), await SetAsync(api, false).ConfigureAwait(false));
                Assert.False(network.HasLink(first.Name));
                Assert.False(network.HasLink(second.Name));
                Assert.True(network.HasLink("unmanaged"));
                Assert.Equal(new State(false, true), await ReadAsync(api).ConfigureAwait(false));
                Assert.Empty(app.Services.GetRequiredService<EndpointKeeper>().Lost([first, second]));
                using var applied = await api.PostAsync("/api/configs/apply", null).ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
                Assert.False(network.HasLink(first.Name));
                Assert.False(network.HasLink(second.Name));
                Assert.Empty(kernel.Updates);
                Assert.True((await bench.Configs.FindAsync(first.Id, default).ConfigureAwait(false))!.IsEnabled);
                Assert.True((await bench.Configs.FindAsync(second.Id, default).ConfigureAwait(false))!.IsEnabled);
                Assert.False((await bench.Configs.FindAsync(disabled.Id, default).ConfigureAwait(false))!.IsEnabled);
                Assert.Equal(peer.PublicKey, (await bench.Clients.FindAsync(peer.Id, default).ConfigureAwait(false))!.PublicKey);
            }

            var freshNetwork = new Ledger();
            freshNetwork.Links.Add(first.Name);
            var freshKernel = new Kernel();
            await using var reopened = await AppAsync(bench, marker, freshNetwork, freshKernel).ConfigureAwait(false);
            await BootAsync(reopened).ConfigureAwait(false);
            using var next = Api(reopened);
            Assert.Equal(new State(false, true), await ReadAsync(next).ConfigureAwait(false));
            Assert.False(freshNetwork.HasLink(first.Name));
            Assert.False(freshNetwork.HasLink(second.Name));
            Assert.Empty(freshKernel.Updates);
            var saved = await AddPeerAsync(bench, first.Id, "while-stopped", "10.91.1.4/32").ConfigureAwait(false);

            Assert.Equal(new State(true, true), await SetAsync(next, true).ConfigureAwait(false));
            Assert.True(freshNetwork.IsUp(first.Name));
            Assert.True(freshNetwork.IsUp(second.Name));
            Assert.False(freshNetwork.HasLink(disabled.Name));
            var installed = freshKernel.Updates.SelectMany(one => one.Peers).Where(one => !one.Remove).Select(one => one.PublicKey).ToArray();
            Assert.Contains(peer.PublicKey, installed);
            Assert.Contains(other.PublicKey, installed);
            Assert.Contains(saved.PublicKey, installed);
            Assert.DoesNotContain(off.PublicKey, installed);
            Assert.DoesNotContain(unstarted.PublicKey, installed);
            Assert.Equal(new State(true, true), await ReadAsync(next).ConfigureAwait(false));
            Assert.True(new EndpointRuntime(marker).Running);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task StartingWithARefusedInterfaceReportsIncompleteAndCanBeRetried()
    {
        using var bench = new Bench();
        var directory = Directory.CreateTempSubdirectory("ag914-");
        try
        {
            var endpoint = await AddAsync(bench, "awg914", "10.91.4.1/24").ConfigureAwait(false);
            var network = new Ledger();
            await using var app = await AppAsync(bench, Path.Combine(directory.FullName, "awg-stopped"), network, new Kernel()).ConfigureAwait(false);
            using var api = Api(app);
            Assert.Equal(new State(false, true), await SetAsync(api, false).ConfigureAwait(false));

            network.Refuses = "up " + endpoint.Name;
            Assert.Equal(new State(true, false), await SetAsync(api, true).ConfigureAwait(false));
            Assert.Equal(new State(true, false), await ReadAsync(api).ConfigureAwait(false));

            network.Refuses = string.Empty;
            Assert.Equal(new State(true, true), await SetAsync(api, true).ConfigureAwait(false));
            Assert.True(network.IsUp(endpoint.Name));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ReadStateCanSeeTheModeButCannotChangeItAndAnonymousRequestsAreRejected()
    {
        using var bench = new Bench();
        var directory = Directory.CreateTempSubdirectory("ag914-");
        try
        {
            await using var app = await AppAsync(bench, Path.Combine(directory.FullName, "awg-stopped"), new Ledger(), new Kernel()).ConfigureAwait(false);
            using var api = Api(app);
            api.DefaultRequestHeaders.Add("X-Test-Access", "read");
            Assert.Equal(new State(true, true), await ReadAsync(api).ConfigureAwait(false));
            using var refused = await api.PutAsJsonAsync(Control, new { running = false }).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal(new State(true, true), await ReadAsync(api).ConfigureAwait(false));
            api.DefaultRequestHeaders.Remove("X-Test-Access");
            api.DefaultRequestHeaders.Add("X-Test-Access", "anonymous");
            using var status = await api.GetAsync(Control).ConfigureAwait(false);
            using var stop = await api.PutAsJsonAsync(Control, new { running = false }).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Unauthorized, status.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, stop.StatusCode);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static Task<WebApplication> AppAsync(Bench bench, string marker, Ledger host, Kernel kernel) =>
        PlainWireGuardApiTests.CreateAsync(bench, devices: kernel, services: services =>
        {
            var commands = new Tools();
            commands.Answers.Add("ip -j -d link show dev ", new CommandResult(1, string.Empty, "Cannot find device"));
            services.AddSingleton<IHostCommands>(commands);
            services.AddSingleton<IHostNetwork>(host);
            services.AddSingleton(new EndpointRuntime(marker));
            services.AddSingleton(provider => new SharedUdpHost(provider.GetRequiredService<UdpPorts>(), host, kernel,
                provider.GetRequiredService<ILogger<SharedUdpHost>>(), runtime: provider.GetRequiredService<EndpointRuntime>()));
        }, configure: app =>
        {
            app.Use(async (context, next) =>
            {
                var access = context.Request.Headers["X-Test-Access"].ToString();
                if (access == "read")
                {
                    context.Items["amneziageo.caller"] = new Principal(1, "reader", AuthScheme.Password, 1,
                        new HashSet<string> { Scopes.ReadState }, "reader");
                }
                else if (access == "anonymous")
                {
                    context.Items.Remove("amneziageo.caller");
                }

                await next(context).ConfigureAwait(false);
            });
            app.MapAwg();
        });

    private static async Task BootAsync(WebApplication app)
    {
        var config = ActivatorUtilities.CreateInstance<ConfigBoot>(app.Services);
        await config.StartAsync(default).ConfigureAwait(false);
        var clients = ActivatorUtilities.CreateInstance<ClientBoot>(app.Services);
        await clients.StartAsync(default).ConfigureAwait(false);
    }

    private static HttpClient Api(WebApplication app) => new() { BaseAddress = new Uri(app.Urls.Single()) };

    private static Task<State?> ReadAsync(HttpClient api) => api.GetFromJsonAsync<State>(Control);

    private static async Task<State?> SetAsync(HttpClient api, bool running)
    {
        using var response = await api.PutAsJsonAsync(Control, new { running }).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<State>().ConfigureAwait(false);
    }

    private static async Task<ServerConfig> AddAsync(Bench bench, string name, string address, bool enabled = true)
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        var found = await bench.Configs.AddAsync(ConfigDefaults.Fresh(name) with
        {
            Address = [address], ListenPort = port, ServicesPort = port, IsEnabled = enabled, WebSocket = false,
        }, default).ConfigureAwait(false);
        Assert.True(found.IsOk, found.Message);

        return found.Record!;
    }

    private static async Task<TunnelClient> AddPeerAsync(Bench bench, long configId, string name, string address, bool enabled = true)
    {
        var result = await bench.Clients.AddAsync(ClientDefaults.Fresh(configId, name) with { Address = [address], IsEnabled = enabled },
            default).ConfigureAwait(false);
        Assert.True(result.IsOk, result.Message);

        return result.Record!;
    }

    private sealed record State(bool Running, bool Settled);
}
