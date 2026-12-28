using System.Net;
using System.Security.Cryptography.X509Certificates;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Subscriptions;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Core.Tls;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public partial class ServiceTests
{
#pragma warning disable xUnit1030
    [Fact]
    public async Task CatalogCertificateServesAndAdvertisesTheSeparateSubscription()
    {
        const string host = "localhost";
        var listen = IPAddress.Loopback.ToString();
        var port = Free();
        var now = DateTimeOffset.UtcNow;
        using var place = new Issuing.Place();
        using var root = Issuing.Root("CN=subscription test authority", now);
        using var leaf = Issuing.Leaf(root, host, now.AddMinutes(-1), now.AddDays(1));
        var chain = Issuing.Write(place.Root, leaf);
        var files = new Dictionary<long, CertificateFiles> { [1] = new(chain, Path.Combine(place.Root, "privkey.pem")) };
        var selection = new CertificateSelection();
        var settings = SubscriptionDefaults.Settings with { Separate = true, Port = port, Listen = [listen], Path = "sub" };
        var panel = PanelDefaults.Settings;
        var options = new WebOptions();
        using var bench = new Bench(configure: services => services.AddSingleton(selection));
        var endpoint = (await bench.Configs.AddAsync(ConfigDefaults.Fresh("awg1"), CancellationToken.None).ConfigureAwait(false)).Record!;
        var client = (await bench.Clients.AddAsync(ClientDefaults.Fresh(endpoint.Id, "phone"),
            CancellationToken.None).ConfigureAwait(false)).Record!;

        selection.Update([new CertificateBinding(1, TlsTransport.Udp, listen, port, host)], files);
        Assert.Equal($"http://{host}:{port}/sub/{client.SubscriptionId}",
            SubscriptionAnswer.Address(settings, panel, false, host, endpoint, client.SubscriptionId, selection));

        selection.Update([new CertificateBinding(1, TlsTransport.Tcp, listen, port, host)], files);
        var state = new SubscriptionState();
        var certificates = new SubscriptionCertificates(state, panel, options, new CertificateVerdicts(roots: [root]),
            NullLogger<SubscriptionCertificates>.Instance, selection);
        var server = new SubscriptionServer(bench.Scopes, state, panel, options, NullLogger<SubscriptionServer>.Instance,
            certificates: certificates, selection: selection);
        try
        {
            Assert.Empty(await server.ApplyAsync(settings, CancellationToken.None).ConfigureAwait(false));
            var url = SubscriptionAnswer.Address(settings, panel, false, host, endpoint, client.SubscriptionId, selection);
            Assert.Equal($"https://{host}:{port}/sub/{client.SubscriptionId}", url);
            Assert.Equal(CertificateVerdict.Good, certificates.Of(url));

            var context = new DefaultHttpContext();
            context.Request.Host = new HostString(host);
            var peer = new HelloPeer(client, endpoint, null, context);
            var subscriptions = new SubscriptionOffer(state, panel, options, bench.Scopes, certificates);
            var offered = Assert.IsType<SubscriptionFeature>(await subscriptions.OfferAsync(peer, CancellationToken.None).ConfigureAwait(false));
            Assert.Equal(url, offered.Url);
            Assert.Empty(offered.Fault);

            var configurations = new ConfigsOffer(state, panel, options, bench.Scopes);
            var configs = Assert.IsType<ConfigsFeature>(await configurations.OfferAsync(peer, CancellationToken.None).ConfigureAwait(false));
            var config = Assert.Single(configs.Items);
            Assert.Equal(url + "/" + config.Id, config.Url);

            var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
            policy.CustomTrustStore.Add(root);
            using var handler = new SocketsHttpHandler { UseProxy = false, SslOptions = { CertificateChainPolicy = policy } };
            using var http = new HttpClient(handler);
            using var response = await http.GetAsync(offered.Url).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var configResponse = await http.GetAsync(config.Url).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.OK, configResponse.StatusCode);

            selection.Update([], files);
            Assert.Empty(await server.RestoreSharedAsync(CancellationToken.None).ConfigureAwait(false));
            using var connection = new System.Net.Sockets.TcpClient();
            await Assert.ThrowsAsync<System.Net.Sockets.SocketException>(
                () => connection.ConnectAsync(IPAddress.Loopback, port)).ConfigureAwait(false);
        }
        finally
        {
            await server.DisposeAsync().ConfigureAwait(false);
        }
    }
#pragma warning restore xUnit1030
}
