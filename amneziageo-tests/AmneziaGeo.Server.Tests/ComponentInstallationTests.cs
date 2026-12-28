using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using AmneziaGeo.Server.Routing.Proxy;
using AmneziaGeo.Server.Api.ClientUpdates;
using AmneziaGeo.Server.Api.Components;
using AmneziaGeo.Server.Api.Configs;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Api.Updates;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Route;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AmneziaGeo.Server.Tests;

public sealed class ComponentInstallationTests
{
    [Fact]
    public async Task NamedPanelDoesNotReadOrControlHostComponents()
    {
        using var bench = new Bench();
        var directory = Directory.CreateTempSubdirectory("roles-");
        try
        {
            new LocalRoles(true, true, true, true).Write(Path.Combine(directory.FullName, "installed-roles.json"));
            await using var app = await StartAsync(bench, directory).ConfigureAwait(false);
            var local = app.Services.GetRequiredService<LocalComponents>();
            var options = new UpdateOptions { Docker = Path.Combine(directory.FullName, "missing.sock") };
            var runtime = new ComponentRuntime(options, local, key => key switch
            {
                UpdateModes.ContainerVariable => "1",
                "AMNEZIAGEO_INSTANCE" => "office",
                _ => null,
            });

            var catalog = await runtime.ReadAsync(default).ConfigureAwait(false);
            Assert.Equal(local.Catalog, catalog);
            foreach (var role in new[] { "updates", "proxy", "subscriptions", "configs" })
            {
                Assert.Equal("local", catalog.Of(role).Kind);
                Assert.Equal(catalog.Of(role), await runtime.ChangeAsync(role, false, default).ConfigureAwait(false));
            }

            local.Set(local.Roles.With("proxy", false));
            Assert.Equal(ComponentStatus.Missing, await runtime.ChangeAsync("proxy", true, default).ConfigureAwait(false));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void KeepsThePanelAndPeerManagementWithoutLocalRoles()
    {
        var roles = new LocalRoles(false, false, false, false);
        foreach (var path in new[] { "/api/configs", "/api/panel/awg", "/api/CLIENTS/5", "/api/proxies",
            "/api/subscription", "/api/client-updates", "/api/balancers", "/api/templates/routing",
            "/api/geo/sources", "/api/panel/names", "/api/panel/proxy-names" })
        {
            Assert.False(roles.Allows(path));
        }

        Assert.True(roles.Allows("/api/federation/peers"));
        Assert.True(roles.Allows("/api/components/proxy/installation"));
        Assert.True(roles.Allows("/api/panel"));
        Assert.True(roles.With("proxy", true).Allows("/api/proxies"));
        Assert.True(roles.With("proxy", true).Allows("/api/panel/proxy-names"));
        Assert.False(roles.With("proxy", true).Allows("/api/panel/names"));
        Assert.True(roles.With("amnezia", true).Allows("/api/panel/names"));
        Assert.True(roles.With("amnezia", true).Allows("/api/geo/entries"));
        Assert.False(roles.With("amnezia", true).Allows("/api/panel/proxy-names"));
        Assert.Throws<ArgumentOutOfRangeException>(() => roles.With("configs", true));
    }

    [Fact]
    public async Task DistinguishesInstalledPanelRolesFromReadAccessToRunningServices()
    {
        using var bench = new Bench();
        var directory = Directory.CreateTempSubdirectory("roles-");
        try
        {
            await using var app = await StartAsync(bench, directory).ConfigureAwait(false);
            using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            var local = app.Services.GetRequiredService<LocalComponents>();
            local.Set(new(false, true, false, false));
            api.DefaultRequestHeaders.Add("X-View", "read");
            using var denied = await api.GetAsync("/api/components/installed").ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            var catalog = await api.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/components").ConfigureAwait(false);
            Assert.Equal("proxy", Assert.Single(catalog.GetProperty("embedded").EnumerateArray()).GetString());
            Assert.True(catalog.GetProperty("proxy").GetProperty("installed").GetBoolean());
            api.DefaultRequestHeaders.Remove("X-View");
            api.DefaultRequestHeaders.Add("X-View", "access");
            using var hidden = await api.GetAsync("/api/components").ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Forbidden, hidden.StatusCode);
            var roles = await api.GetFromJsonAsync<string[]>("/api/components/installed").ConfigureAwait(false);
            Assert.NotNull(roles);
            Assert.Equal(["proxy"], roles);
            local.Set(new(true, false, true, true));
            var changed = await api.GetFromJsonAsync<string[]>("/api/components/installed").ConfigureAwait(false);
            Assert.NotNull(changed);
            Assert.Equal(["amnezia", "subscriptions", "updates"], changed);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task StaleChecksCannotRestoreVpnFailuresAfterSwitchingToProxyOnly()
    {
        using var bench = new Bench();
        var directory = Directory.CreateTempSubdirectory("roles-");
        try
        {
            await using var app = await StartAsync(bench, directory, monitor: true).ConfigureAwait(false);
            using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            var local = app.Services.GetRequiredService<LocalComponents>();
            var watch = app.Services.GetRequiredService<ServiceWatch>();
            var dns = app.Services.GetRequiredService<DnsState>();
            dns.Took(DnsDefaults.Settings with { IsEnabled = true });
            dns.Stopped("port busy");
            var rule = new RouteRule { Id = 1, Name = "direct", Action = RouteAction.Direct, Dns = ["9.9.9.9"] };
            var plan = RoutePlan.Build([rule], [], GeoIndex.Load([], new MemoryGeoFiles()), ["awg1"], dns.Settings);
            var failures = new DnsFailureReport(() => plan);
            dns.Observe(failures);
            failures.Write(DnsRouting.Select(plan, "example.test").Path, failures.Begin(), "timed out");
            var initial = await watch.CheckAsync(default).ConfigureAwait(false);
            Assert.Contains(initial.Services, item => item.Kind == ServiceChecks.Resolver && !item.Works);
            Assert.Single(initial.DnsFailures);
            local.Set(new(false, true, false, false));
            Assert.Empty(watch.Report.Services);
            Assert.Empty(watch.Report.DnsFailures);
            Assert.False(local.Watch(initial));
            var changed = await watch.CheckAsync(default).ConfigureAwait(false);
            Assert.Empty(changed.Services);
            Assert.Empty(changed.DnsFailures);
            Assert.Equal("stopped", local.Catalog.Proxy.State);
            Assert.False(local.Catalog.Subscriptions.Installed);
            _ = watch.Changes.Request(ServiceChanges.Installation);
            Assert.Equal([ServiceChecks.Proxy, ServiceChecks.Certificate], watch.Report.Checking);
            api.DefaultRequestHeaders.Add("X-View", "read");
            var body = await api.GetStringAsync("/api/overview/services").ConfigureAwait(false);
            Assert.DoesNotContain("port busy", body, StringComparison.Ordinal);
            Assert.DoesNotContain("timed out", body, StringComparison.Ordinal);
            Assert.DoesNotContain("installation", body, StringComparison.OrdinalIgnoreCase);
            api.DefaultRequestHeaders.Remove("X-View");
            api.DefaultRequestHeaders.Add("X-View", "access");
            using var denied = await api.GetAsync("/api/overview/services").ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            local.Set(new(false, false, false, false));
            local.Set(new(false, true, false, false));
            Assert.False(local.Watch(changed));
            Assert.Null(watch.Report.Checked);
            Assert.Equal("unknown", local.Catalog.Proxy.State);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InstalledUpdatesStayOffUntilEnabledAndKeepTheSavedChoice()
    {
        using var bench = new Bench();
        var directory = Directory.CreateTempSubdirectory("roles-");
        try
        {
            new LocalRoles(true, true, true, true).Write(Path.Combine(directory.FullName, "installed-roles.json"));
            var folder = Path.Combine(directory.FullName, "releases");
            var request = new ClientUpdateRequest(true, "own", null, null, folder, 0, "downloads", true);
            await using (var app = await StartAsync(bench, directory, monitor: true).ConfigureAwait(false))
            {
                using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
                var local = app.Services.GetRequiredService<LocalComponents>();
                var watch = app.Services.GetRequiredService<ServiceWatch>();
                var settings = await api.GetFromJsonAsync<ClientUpdateResponse>("/api/client-updates").ConfigureAwait(false);
                Assert.NotNull(settings);
                Assert.False(settings.IsEnabled);
                Assert.Empty(settings.Url);
                Assert.Null(app.Services.GetRequiredService<ClientUpdateServer>().Hub);
                Assert.Equal(LocalComponents.Embedded("stopped"), local.Catalog.Updates);
                Assert.Contains("updates stopped", File.ReadAllLines(Path.Combine(directory.FullName, LocalComponents.FileName)));
                using var off = await api.GetAsync("/downloads/status").ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);
                api.DefaultRequestHeaders.Add("X-View", "read");
                using var deniedPower = await api.PutAsync("/api/client-updates/enabled/true", null).ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.Forbidden, deniedPower.StatusCode);
                using var denied = await api.PutAsJsonAsync("/api/client-updates", request).ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                Assert.False(Directory.Exists(folder));
                api.DefaultRequestHeaders.Remove("X-View");

                using var enabled = await api.PutAsJsonAsync("/api/client-updates", request).ConfigureAwait(false);
                enabled.EnsureSuccessStatusCode();
                await watch.CheckAsync(default).ConfigureAwait(false);
                Assert.Equal("running", local.Catalog.Updates.State);
                Assert.NotNull(app.Services.GetRequiredService<ClientUpdateServer>().Hub);
                var saved = await enabled.Content.ReadFromJsonAsync<ClientUpdateResponse>().ConfigureAwait(false);
                Assert.NotNull(saved);
                api.DefaultRequestHeaders.Authorization = new("Bearer", saved.Token);
                using var active = await api.GetAsync("/downloads/status").ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.OK, active.StatusCode);
            }

            await using (var restarted = await StartAsync(bench, directory, monitor: true).ConfigureAwait(false))
            {
                using var api = new HttpClient { BaseAddress = new Uri(restarted.Urls.Single()) };
                var local = restarted.Services.GetRequiredService<LocalComponents>();
                Assert.NotNull(restarted.Services.GetRequiredService<ClientUpdateServer>().Hub);
                Assert.NotEqual("stopped", local.Catalog.Updates.State);
                var watch = restarted.Services.GetRequiredService<ServiceWatch>();
                await watch.CheckAsync(default).ConfigureAwait(false);
                Assert.Equal("running", local.Catalog.Updates.State);
                await ChangeAsync(api, "updates", false).ConfigureAwait(false);
                Assert.False(local.Catalog.Updates.Installed);
                await ChangeAsync(api, "updates", true).ConfigureAwait(false);
                Assert.NotEqual("stopped", local.Catalog.Updates.State);
                Assert.NotNull(restarted.Services.GetRequiredService<ClientUpdateServer>().Hub);
                var restricted = request with { LinkedOnly = true };
                using var edit = await api.PutAsJsonAsync("/api/client-updates", restricted).ConfigureAwait(false);
                edit.EnsureSuccessStatusCode();
                using var disabled = await api.PutAsync("/api/client-updates/enabled/false", null).ConfigureAwait(false);
                disabled.EnsureSuccessStatusCode();
                using var started = await api.PutAsync("/api/client-updates/enabled/true", null).ConfigureAwait(false);
                started.EnsureSuccessStatusCode();
                var current = await started.Content.ReadFromJsonAsync<ClientUpdateResponse>().ConfigureAwait(false);
                Assert.NotNull(current);
                Assert.True(current.IsEnabled);
                Assert.True(current.LinkedOnly);
                Assert.True(current.Default);
                Assert.Empty(current.Url);
                Assert.Equal("downloads", current.Path);
                Assert.Equal(folder, current.Directory);
                using var finalStop = await api.PutAsync("/api/client-updates/enabled/false", null).ConfigureAwait(false);
                finalStop.EnsureSuccessStatusCode();
                using var off = await api.GetAsync("/downloads/status").ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);
            }

            await using var stopped = await StartAsync(bench, directory).ConfigureAwait(false);
            Assert.Equal("stopped", stopped.Services.GetRequiredService<LocalComponents>().Catalog.Updates.State);
            Assert.Null(stopped.Services.GetRequiredService<ClientUpdateServer>().Hub);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ChangesOnlyLocalRolesAndRetainsTheirStateAcrossRestarts()
    {
        using var bench = new Bench();
        var directory = Directory.CreateTempSubdirectory("roles-");
        try
        {
            await using (var app = await StartAsync(bench, directory).ConfigureAwait(false))
            {
                using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
                var saved = app.Services.GetRequiredService<LocalComponents>();
                using var unsupported = await api.PutAsJsonAsync("/api/components/configs/installation",
                    new { installed = false }).ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
                using var empty = await api.PutAsJsonAsync("/api/components/proxy/installation", new { }).ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
                foreach (var role in new[] { "amnezia", "proxy", "updates", "subscriptions" })
                {
                    api.DefaultRequestHeaders.Add("X-View", "read");
                    await ChangeAsync(api, role, false, HttpStatusCode.Forbidden).ConfigureAwait(false);
                    api.DefaultRequestHeaders.Remove("X-View");
                    await ChangeAsync(api, role, true).ConfigureAwait(false);
                    Assert.True(saved.Catalog.Of(role).Installed);
                    if (role == "updates")
                    {
                        Assert.Equal("stopped", saved.Catalog.Updates.State);
                    }

                    await ChangeAsync(api, role, false).ConfigureAwait(false);
                    Assert.False(saved.Catalog.Of(role).Installed);
                }

                Assert.False(app.Services.GetRequiredService<FrontOptions>().Enabled);
                Assert.False(app.Services.GetRequiredService<EndpointRuntime>().Running);
                Assert.False(app.Services.GetRequiredService<SubscriptionState>().Current.IsEnabled);
                using var blocked = await api.PutAsJsonAsync("/api/panel/awg", new { running = true }).ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.NotFound, blocked.StatusCode);
                Assert.False(app.Services.GetRequiredService<EndpointRuntime>().Running);
            }

            await using var restarted = await StartAsync(bench, directory).ConfigureAwait(false);
            using var second = new HttpClient { BaseAddress = new Uri(restarted.Urls.Single()) };
            var local = restarted.Services.GetRequiredService<LocalComponents>();
            Assert.Equal(new LocalRoles(false, false, false, false), local.Roles);
            Assert.False(restarted.Services.GetRequiredService<SubscriptionState>().Current.IsEnabled);
            await ChangeAsync(second, "proxy", true).ConfigureAwait(false);
            Assert.Equal(new LocalRoles(false, true, false, false), local.Roles);
            Assert.True(restarted.Services.GetRequiredService<FrontOptions>().Enabled);
            await ChangeAsync(second, "subscriptions", true).ConfigureAwait(false);
            Assert.True(restarted.Services.GetRequiredService<SubscriptionState>().Current.IsEnabled);
            await ChangeAsync(second, "amnezia", true).ConfigureAwait(false);
            Assert.True(restarted.Services.GetRequiredService<EndpointRuntime>().Running);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ListsAllPeerRolesWithoutExposingThePanelPathOrPolicy()
    {
        using var bench = new Bench();
        var directory = Directory.CreateTempSubdirectory("roles-");
        try
        {
            var store = new FederationStore(bench.Db);
            var roles = """[{"role":"proxy","direction":"receive"},{"role":"subscriptions","direction":"receive"}]""";
            Assert.True(await store.AddPeerAsync(Guid.NewGuid(), "https://peer.example.org:8443/private-path/",
                roles, DateTimeOffset.UtcNow, default).ConfigureAwait(false));
            await using var app = await StartAsync(bench, directory).ConfigureAwait(false);
            using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            app.Services.GetRequiredService<LocalComponents>().Set(new(false, false, false, false));
            api.DefaultRequestHeaders.Add("X-View", "read");
            var list = await api.GetStringAsync("/api/components/peers").ConfigureAwait(false);
            Assert.Contains("peer.example.org:8443", list, StringComparison.Ordinal);
            Assert.Contains("proxy", list, StringComparison.Ordinal);
            Assert.Contains("subscriptions", list, StringComparison.Ordinal);
            Assert.DoesNotContain("private-path", list, StringComparison.Ordinal);
            Assert.DoesNotContain("policy", list, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("credentials", list, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("[]", await api.GetStringAsync("/api/components/tunnels").ConfigureAwait(false));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RevertsTheListenerAndCatalogIfTheManifestCannotBeWritten()
    {
        using var bench = new Bench();
        var directory = Directory.CreateTempSubdirectory("roles-");
        try
        {
            await using var app = await StartAsync(bench, directory).ConfigureAwait(false);
            using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            var local = app.Services.GetRequiredService<LocalComponents>();
            var state = app.Services.GetRequiredService<SubscriptionState>();
            var original = state.Current;
            Assert.True(local.Catalog.Subscriptions.Installed);
            Assert.True(original.IsEnabled);
            directory.CreateSubdirectory("installed-roles.json");
            await ChangeAsync(api, "subscriptions", false, HttpStatusCode.Conflict).ConfigureAwait(false);
            Assert.True(local.Catalog.Subscriptions.Installed);
            Assert.Equal(original.Path, state.Current.Path);
            Assert.True(state.Current.IsEnabled);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PausesOnlyLocalProxyListenersAndRestoresThemAfterRestart()
    {
        using var bench = new Bench();
        var directory = Directory.CreateTempSubdirectory("proxy-pause-");
        try
        {
            var manifest = Path.Combine(directory.FullName, "installed-roles.json");
            new LocalRoles(true, true, true, true).Write(manifest);
            const string path = "/api/components/proxy/";
            await using (var app = await StartAsync(bench, directory, true).ConfigureAwait(false))
            {
                using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
                api.DefaultRequestHeaders.Add("X-View", "read");
                using var denied = await api.PostAsync(path + "stop", null).ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                api.DefaultRequestHeaders.Remove("X-View");
                using var empty = await api.PostAsync(path + "start", null).ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.Conflict, empty.StatusCode);
                using var stopped = await api.PostAsync(path + "stop", null).ConfigureAwait(false);
                Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
                Assert.False(app.Services.GetRequiredService<FrontOptions>().Enabled);
                Assert.True(app.Services.GetRequiredService<LocalComponents>().Roles.Proxy);
                Assert.True(app.Services.GetRequiredService<SubscriptionState>().Current.IsEnabled);
            }

            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var certificate = ProxyEndpointTests.Certificate(directory.FullName, "proxy");
            var store = new TransportProxyStore(bench.Db);
            var saved = await store.SaveAsync(0, new TransportProxyEntity
            {
                Name = "relay", Host = "proxy.example.net", Port = port, Path = "relay",
                Certificate = certificate.Chain, CertificateKey = certificate.Key, Pin = certificate.Pin,
            }, default).ConfigureAwait(false);
            await using var restarted = await StartAsync(bench, directory, true).ConfigureAwait(false);
            using var second = new HttpClient { BaseAddress = new Uri(restarted.Urls.Single()) };
            var local = restarted.Services.GetRequiredService<LocalComponents>();
            Assert.True(local.Roles.ProxyPaused);
            Assert.Equal("stopped", local.Catalog.Proxy.State);
            using var started = await second.PostAsync(path + "start", null).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
            Assert.Equal("running", local.Catalog.Proxy.State);
            var endpoints = restarted.Services.GetRequiredService<ServiceServer>();
            Assert.True(endpoints.ListensOn(port));
            using var connection = new TcpClient();
            await connection.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
            Assert.False(LocalRoles.Read(manifest, local.Roles).ProxyPaused);
            using var paused = await second.PostAsync(path + "stop", null).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
            Assert.False(endpoints.ListensOn(port));
            listener.Start();
            listener.Stop();
            Assert.Equal("stopped", local.Catalog.Proxy.State);
            Assert.True((await store.FindAsync(saved.Id, default).ConfigureAwait(false))!.IsEnabled);
            var runner = Assert.IsType<ProxyEndpointTests.Fronts>(restarted.Services.GetRequiredService<IProxyRunner>());
            runner.Down = true;
            using var failure = await second.PostAsync(path + "start", null).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.Conflict, failure.StatusCode);
            Assert.True(local.Roles.ProxyPaused);
            Assert.False(endpoints.ListensOn(port));
            Assert.True(LocalRoles.Read(manifest, local.Roles).ProxyPaused);
            Assert.True(restarted.Services.GetRequiredService<SubscriptionState>().Current.IsEnabled);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task ChangeAsync(HttpClient api, string role, bool installed, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await api.PutAsJsonAsync($"/api/components/{role}/installation", new { installed }).ConfigureAwait(false);
        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task<WebApplication> StartAsync(Bench bench, DirectoryInfo directory, bool monitor = false)
    {
        var app = await PlainWireGuardApiTests.CreateAsync(bench, services: services =>
        {
            services.AddSingleton(new PanelHealth(string.Empty, Path.Combine(directory.FullName, "health")));
            services.AddSingleton(new UpdateOptions());
            services.AddSingleton(provider => new LocalComponents(provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetRequiredService<PanelHealth>(), provider.GetRequiredService<ClientUpdateState>(),
                provider.GetRequiredService<ILogger<LocalComponents>>(), directory.FullName));
            services.AddSingleton<ComponentRuntime>();
            if (monitor)
            {
                services.AddSingleton<IProxyRunner>(new ProxyEndpointTests.Fronts());
                services.AddOverview();
                services.AddSingleton(new ListenPlan([], [], []));
                services.AddSingleton<ServiceWatch>();
            }
        }, configure: app =>
        {
            app.Use(async (context, next) =>
            {
                if (context.Request.Headers.TryGetValue("X-View", out var view))
                {
                    var scope = view == "access" ? Scopes.ManageAccess : Scopes.ReadState;
                    context.Items["amneziageo.caller"] = new Principal(1, "viewer", AuthScheme.Password, 1,
                        new HashSet<string> { scope }, "viewer");
                }

                await next(context).ConfigureAwait(false);
            });
            app.UseClientUpdates();
            app.UseInstalledComponents();
            app.MapClientUpdates();
            app.MapComponents();
            app.MapAwg();
            if (monitor)
            {
                app.MapOverview();
            }
        }).ConfigureAwait(false);
        await app.Services.GetRequiredService<LocalComponents>().LoadAsync(default).ConfigureAwait(false);
        await app.Services.GetRequiredService<SubscriptionServer>().StartAsync(default).ConfigureAwait(false);
        await app.Services.GetRequiredService<ClientUpdateServer>().StartAsync(default).ConfigureAwait(false);

        return app;
    }
}
