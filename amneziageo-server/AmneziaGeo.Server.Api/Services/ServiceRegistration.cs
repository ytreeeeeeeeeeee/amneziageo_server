using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Routing.XHttp;
using Microsoft.AspNetCore.Http.Features;
using AmneziaGeo.Server.Core.Proxy;
using AmneziaGeo.Server.Routing.Host;
using AmneziaGeo.Server.Routing.Proxy;

namespace AmneziaGeo.Server.Api.Services;

/// <summary>
/// Where the files of the websocket fronts are written.
/// </summary>
public sealed class FrontOptions
{
    /// <summary>
    /// The section the settings are read from.
    /// </summary>
    public const string Section = "Proxy";

    public bool Enabled { get; set; } = true;

    public bool Isolated { get; set; }

    /// <summary>
    /// The directory the fronts take their files from.
    /// </summary>
    public string Directory { get; set; } = ProxyDefaults.Directory;
}

/// <summary>
/// Registers the services of the endpoints.
/// </summary>
public static class ServiceRegistration
{
    /// <summary>
    /// Adds the hello, the measurement, the signal to disconnect, the websocket fronts and the server that answers
    /// them.
    /// </summary>
    public static IServiceCollection AddEndpointServices(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new FrontOptions();
        configuration.GetSection(FrontOptions.Section).Bind(options);

        services.AddSingleton(options);
        services.AddScoped<AmneziaGeo.Server.Api.Proxies.ProxyRules>();
        services.AddSingleton<IProxyRunner>(provider => options.Isolated
            ? new ChildProxies(options.Directory, Path.Combine(AppContext.BaseDirectory, "AmneziaGeo.Server.Proxy.Host"))
            : SystemdProxies.Runs
            ? new SystemdProxies(provider.GetRequiredService<IHostCommands>())
            : new ChildProxies(options.Directory));
        services.AddSingleton(provider =>
            new ProxyHost(
                provider.GetRequiredService<IHostNetwork>(),
                provider.GetRequiredService<IProxyRunner>(),
                options.Directory,
                provider.GetRequiredService<ILogger<ProxyHost>>()));
        services.AddSingleton<SpeedTickets>();
        services.AddSingleton<IHelloFeature, WebSocketOffer>();
        services.AddSingleton<IHelloFeature, ProxyOffer>();
        services.AddSingleton<IHelloFeature>(provider => new ProxyOffer(provider.GetRequiredService<IServiceScopeFactory>(), true, options));
        services.AddSingleton<IHelloFeature, InboundOffer>();
        services.AddSingleton<IHelloFeature, InboundAccessOffer>();
        services.AddSingleton<IHelloFeature, DisconnectOffer>();
        services.AddSingleton<IHelloFeature, RoutingOffer>();
        services.AddSingleton<IHelloFeature, SpeedOffer>();
        services.AddSingleton<IHelloFeature, InsideOffer>();
        services.AddSingleton<IHelloFeature, ServicesOffer>();
        services.AddSingleton<IHelloFeature, SubscriptionOffer>();
        services.AddSingleton<IHelloFeature, LinkedNodesOffer>();
        services.AddScoped<LinkedVpnTransport>();
        services.AddSingleton<IHelloFeature, SourcesOffer>();
        services.AddSingleton<IHelloFeature, PresetsOffer>();
        services.AddSingleton<IHelloFeature, DnsOffer>();
        services.AddSingleton<UpdatesOffer>();
        services.AddSingleton<IHelloFeature>(provider => provider.GetRequiredService<UpdatesOffer>());
        services.AddSingleton<IHelloFeature, ConfigsOffer>();
        services.AddSingleton<IHelloFeature, DefaultOffer>();
        services.AddSingleton<IHelloFeature, UpdateOffer>();
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<AmneziaGeo.Server.Routing.Udp.UdpPorts>(services);
        services.AddSingleton(new DisconnectSignal());
        services.AddSingleton<ServiceDesk>();
        services.AddSingleton<ServiceShare>();
        services.AddSingleton(provider => new XHttpHost(
            configuration["XHttp:Directory"] ?? Path.Combine(options.Directory, "xhttp"),
            configuration["XHttp:Executable"] ?? Path.Combine(AppContext.BaseDirectory, options.Isolated ? "AmneziaGeo.Server.Proxy.Host" : "wstunnel-get"),
            provider.GetRequiredService<ILogger<XHttpHost>>()));
        services.AddSingleton(provider => new AmneziaGeo.Server.Api.Proxies.QuicHost(Path.Combine(options.Directory, "quic"),
            Path.Combine(AppContext.BaseDirectory, options.Isolated ? "AmneziaGeo.Server.Proxy.Host" : "wstunnel-quic"),
            provider.GetRequiredService<ILoggerFactory>().CreateLogger("QuicHost"), provider.GetRequiredService<AmneziaGeo.Server.Routing.Udp.UdpPorts>(),
            provider.GetService<AmneziaGeo.Server.Core.Tls.CertificateSelection>()));
        services.AddSingleton<ServiceServer>();
        services.AddHostedService<XHttpRefresh>();
        services.AddHostedService(provider => provider.GetRequiredService<ServiceServer>());

        return services;
    }

    /// <summary>
    /// Answers the services of the port the panel shares with them, leaving the path of the panel to the panel.
    /// </summary>
    public static WebApplication UseEndpointServices(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var share = app.Services.GetRequiredService<ServiceShare>();
        var desk = app.Services.GetRequiredService<ServiceDesk>();
        var settings = app.Services.GetRequiredService<PanelSettings>();
        var under = settings.Prefix.Length > 1 ? new PathString(settings.Prefix.TrimEnd('/')) : PathString.Empty;
        app.Use(async (context, next) =>
        {
            if (context.Features.Get<ITlsConnectionFeature>() is null && app.Services.GetService<PanelPlace>() is { Secure: true })
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var panel = under.HasValue && context.Request.Path.StartsWithSegments(under);
            if (!panel && share.Point is { } point && (desk.Takes(context, point) || desk.Strays(context, point)))
            {
                await desk.AnswerAsync(context, point).ConfigureAwait(false);

                return;
            }

            await next(context).ConfigureAwait(false);
        });

        return app;
    }
}
