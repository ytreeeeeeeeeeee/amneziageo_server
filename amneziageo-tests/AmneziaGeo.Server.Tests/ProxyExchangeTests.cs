using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Proxies;
using AmneziaGeo.Server.Api.Services;
using AmneziaGeo.Server.Core.Proxy;

namespace AmneziaGeo.Server.Tests;

public sealed class ProxyExchangeTests
{
    [Fact]
    public void OnlyRunningDestinationsArePublishedWithoutSecrets()
    {
        var proxy = new ProxyServiceEntry(1, "edge", "websocket", "a.example", 443, "secret-path", ["secret-token"],
            Targets: new ProxyTargets(true, [new("VPN.Example.", 51820)]));
        var entries = new ProxyCatalog(1, [
            proxy,
            proxy with { Id = 2, Targets = ProxyTargetRules.LocalOnly },
            proxy with { Id = 3, Targets = null, AllowAnonymous = true, Host = "b.example" },
            proxy with { Id = 4, Host = "down.example" },
        ]);
        var result = ProxyExchange.Publish(entries, new Dictionary<long, string> { [4] = "down" });
        Assert.True(FederationCatalogContract.Valid([result]));
        Assert.Equal(["1", "3"], result.Items.Select(item => item.Id));
        Assert.True(result.Items[0].RequiresAuth);
        Assert.Equal(LinkedNodesOffer.Target("vpn.example", 51820), Assert.Single(result.Items[0].TargetHashes!));
        Assert.False(result.Items[1].RequiresAuth);
        Assert.Equal("*", Assert.Single(result.Items[1].TargetHashes!));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task StaleOrMissingStatusCannotAdvertiseAProxy()
    {
        var ct = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var service = new ProxyExchange(folder.FullName);
            Assert.Equal(["proxy"], await service.ReadAsync(ct).ConfigureAwait(false));
            Assert.Empty(await service.ReadAsync(["updates"], ct).ConfigureAwait(false));
            var file = Path.Combine(folder.FullName, "status.json");
            var catalog = ProxyExchange.Publish(new(1, [new(1, "edge", "websocket", "edge.example", 443, "p", ["token"])]),
                new Dictionary<long, string>());
            Assert.False(Assert.Single(await service.ReadAsync(["proxy"], ct).ConfigureAwait(false)).Available);
            foreach (var seconds in new[] { -30, 0, 30 })
            {
                await ProxyCatalog.WriteAsync(file, new { updated = DateTimeOffset.UtcNow.AddSeconds(seconds), catalog }, ct).ConfigureAwait(false);
                Assert.Equal(seconds == 0, Assert.Single(await service.ReadAsync(["proxy"], ct).ConfigureAwait(false)).Available);
            }
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
