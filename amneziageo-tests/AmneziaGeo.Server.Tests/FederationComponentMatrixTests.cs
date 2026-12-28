using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Tests;

public sealed partial class FederationNodesTests
{
    public static TheoryData<string, string> ComponentDirections()
    {
        var variants = new TheoryData<string, string>();
        foreach (var role in new[] { "amnezia", "subscriptions", "updates", "proxy" })
        {
            foreach (var direction in new[] { "send", "receive", "both" })
            {
                variants.Add(role, direction);
            }
        }

        return variants;
    }

    [Theory]
    [MemberData(nameof(ComponentDirections))]
    public async Task ReinstallPreservesNegotiatedDirections(string role, string direction)
    {
        var ct = TestContext.Current.CancellationToken;
        using var first = new Node("a");
        using var second = new Node("b");
        await ConnectAsync(first, second, ct).ConfigureAwait(false);
        var scope = new FederationRole(role, direction);
        var rejected = await first.Pairing.InviteAsync(new(first.Address, [scope]), ct).ConfigureAwait(false);
        Assert.Equal(409, rejected.Status);
        first.Installed = [role];
        second.Installed = [role];
        var invite = await first.InviteAsync(scope, ct).ConfigureAwait(false);
        var requested = FederationProtocol.Invert([scope]);
        var paired = await second.Pairing.PairAsync(new(invite, second.Address, requested), ct).ConfigureAwait(false);
        Assert.Equal(200, paired.Status);
        var receives = direction != "receive";
        var sends = direction != "send";
        await AssertCatalogAsync(first, sends, true).ConfigureAwait(false);
        await AssertCatalogAsync(second, receives, true).ConfigureAwait(false);
        first.Running = false;
        await AssertCatalogAsync(second, receives, false).ConfigureAwait(false);
        first.Installed = [];
        first.Running = true;
        await AssertCatalogAsync(second, receives, false).ConfigureAwait(false);
        first.Installed = [role];
        await AssertCatalogAsync(first, sends, true).ConfigureAwait(false);
        await AssertCatalogAsync(second, receives, true).ConfigureAwait(false);

        async Task AssertCatalogAsync(Node recipient, bool permitted, bool available)
        {
            var result = await recipient.RefreshAsync(ct).ConfigureAwait(false);
            Assert.Null(result.Error);
            if (!permitted)
            {
                Assert.Empty(result.Catalogs);
                return;
            }

            var catalog = Assert.Single(result.Catalogs);
            Assert.Equal(role, catalog.Role);
            Assert.Equal(available, catalog.Available);
        }
    }

    [Fact]
    public async Task MutualProxyDoesNotExpandOneWaySubscriptions()
    {
        var ct = TestContext.Current.CancellationToken;
        using var first = new Node("a", "proxy", "subscriptions");
        using var second = new Node("b", "proxy");
        await ConnectAsync(first, second, ct).ConfigureAwait(false);
        var invitation = await first.Pairing.InviteAsync(new(first.Address,
            [new("proxy", "both"), new("subscriptions", "both")]), ct).ConfigureAwait(false);
        var token = invitation.Data!.Invitation;
        var offer = await second.Pairing.InspectAsync(new(token), ct).ConfigureAwait(false);
        var roles = offer.Data!.Roles;
        Assert.Equal("both", roles.Single(item => item.Role == "proxy").Direction);
        Assert.Equal("receive", roles.Single(item => item.Role == "subscriptions").Direction);
        var paired = await second.Pairing.PairAsync(new(token, second.Address, roles), ct).ConfigureAwait(false);
        Assert.Equal(200, paired.Status);
        Assert.Equal(["proxy", "subscriptions"], (await second.RefreshAsync(ct).ConfigureAwait(false)).Catalogs.Select(item => item.Role));
        Assert.Equal("proxy", Assert.Single((await first.RefreshAsync(ct).ConfigureAwait(false)).Catalogs).Role);
        second.Installed = ["proxy", "subscriptions"];
        Assert.Equal("proxy", Assert.Single((await first.RefreshAsync(ct).ConfigureAwait(false)).Catalogs).Role);
        Assert.True(await first.Store.RevokePeerAsync(second.Id, ct).ConfigureAwait(false));
        Assert.Empty((await second.RefreshAsync(ct).ConfigureAwait(false)).Catalogs);
    }
}
