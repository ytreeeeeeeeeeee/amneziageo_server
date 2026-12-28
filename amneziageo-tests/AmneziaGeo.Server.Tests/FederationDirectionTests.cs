using System.Buffers.Text;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;

namespace AmneziaGeo.Server.Tests;

public sealed partial class FederationNodesTests
{
    [Fact]
    public void OmittingPublicationPreservesThePreferenceOnlyForPairedSenders()
    {
        const string send = """[{"role":"subscriptions","direction":"send"}]""";
        const string receive = """[{"role":"subscriptions","direction":"receive"}]""";
        var role = new FederationRolePolicy("subscriptions", true, false, false, false, PublishToClients: true);
        var current = new FederationPeerPolicy(1, false, [role]);
        var pause = new FederationRolePolicyRequest("subscriptions", false, null, false, null, null);
        var request = new FederationPolicyRequest(1, DateTimeOffset.UtcNow, null, [pause]);
        var saved = request.Read(current);
        Assert.NotNull(saved);
        var paused = saved.ForDirections(send);
        Assert.NotNull(paused);
        var settings = Assert.Single(paused.Roles);
        Assert.False(settings.SendCatalog);
        Assert.True(settings.PublishToClients);
        var invalid = saved.ForDirections(receive);
        Assert.Null(invalid);
    }

    [Fact]
    public void PolicyRequestDistinguishesUserChoiceFromObsoleteReceiveFlags()
    {
        const string roles = """[{"role":"subscriptions","direction":"both"}]""";
        var current = new FederationPeerPolicy(1, true, [new("subscriptions", true, true, true, true, Own: true)]);
        var choice = new FederationRolePolicyRequest("subscriptions", true, false, true, false, false);
        var legacy = new FederationPolicyRequest(1, DateTimeOffset.UtcNow, false, [choice]);
        var old = legacy.Read(current)!.ForDirections(roles)!;
        Assert.True(Assert.Single(old.Roles).ReceiveCatalog);
        var stop = legacy with { Roles = [choice with { ReceiveEnabled = false }] };
        var paused = stop.Read(current)!.ForDirections(roles)!;
        Assert.False(paused.AutomaticRefresh);
        Assert.True(Assert.Single(paused.Roles).SendCatalog);
        Assert.False(Assert.Single(legacy.Read(paused)!.ForDirections(roles)!.Roles).ReceiveReplicas);
        var resume = legacy with { Roles = [choice with { ReceiveEnabled = true, AllowRecovery = true }] };
        var active = Assert.Single(resume.Read(paused)!.ForDirections(roles)!.Roles);
        Assert.True(active.ReceiveCatalog && active.ReceiveReplicas && active.ServeReplicas && active.AllowRecovery);
        Assert.Null(resume.Read(paused)!.ForDirections("""[{"role":"subscriptions","direction":"send"}]"""));
    }

    [Theory]
    [InlineData("receive")]
    [InlineData("send")]
    public async Task SingleDirectionCanBePausedAndResumedOnlyAsPaired(string direction)
    {
        var ct = TestContext.Current.CancellationToken;
        using var panel = new Node("panel", "subscriptions");
        using var infobar = new Node("infobar", "subscriptions");
        await PairNodesAsync(panel, infobar, [new("subscriptions", direction)], ct).ConfigureAwait(false);
        var first = (await panel.Store.FindExchangeAsync(infobar.Id, ct).ConfigureAwait(false))!;
        var link = first.Credentials!.LinkId;
        var receiving = direction == "receive";
        var paired = Assert.Single(first.Policy.Roles);
        Assert.Equal(receiving, paired.ReceiveCatalog);
        Assert.Equal(!receiving, paired.SendCatalog);
        Assert.Equal(!receiving, paired.PublishToClients);
        Assert.False(await panel.UpdateAsync(role => role with { ReceiveEnabled = true, SendCatalog = true }, ct)
            .ConfigureAwait(false));

        Assert.True(await panel.UpdateAsync(role => role with { ReceiveEnabled = false, SendCatalog = false, PublishToClients = false }, ct)
            .ConfigureAwait(false));
        var store = new FederationStore(panel.Database);
        var paused = (await store.FindExchangeAsync(infobar.Id, ct).ConfigureAwait(false))!;
        Assert.False(paused.Link.Enabled);
        Assert.Null(paused.Credentials);
        Assert.False(paused.Policy.AutomaticRefresh);
        var off = Assert.Single(paused.Policy.Roles);
        Assert.False(off.SendCatalog);
        Assert.False(off.ReceiveCatalog);
        Assert.False(off.ReceiveReplicas);
        Assert.False(off.ServeReplicas);
        Assert.Empty(await store.DueChecksAsync(DateTimeOffset.UtcNow, 1, ct).ConfigureAwait(false));
        Assert.Empty(await store.DueExchangesAsync(DateTimeOffset.UtcNow, 1, ct).ConfigureAwait(false));
        await PollAsync(panel, ct).ConfigureAwait(false);
        Assert.Empty(panel.Calls);
        Assert.False(await store.SetPeerPolicyAsync(infobar.Id, link, first.Policy, ct).ConfigureAwait(false));

        var invalid = paused.Policy with { Roles = [off with { ReceiveEnabled = !receiving, SendCatalog = receiving }] };
        Assert.False(await store.SetPeerPolicyAsync(infobar.Id, link, invalid, ct).ConfigureAwait(false));
        var resumed = paused.Policy with { Roles = [off with { ReceiveEnabled = receiving, SendCatalog = !receiving }] };
        Assert.True(await store.SetPeerPolicyAsync(infobar.Id, link, resumed, ct).ConfigureAwait(false));
        var restored = (await panel.Store.FindExchangeAsync(infobar.Id, ct).ConfigureAwait(false))!;
        Assert.True(restored.Link.Enabled);
        Assert.Equal(first.Peer.RolesJson, restored.Peer.RolesJson);
        Assert.Equal(receiving, restored.Policy.AutomaticRefresh);
        var active = Assert.Single(restored.Policy.Roles);
        Assert.Equal(receiving, active.ReceiveCatalog);
        Assert.Equal(receiving, active.ReceiveReplicas);
        Assert.Equal(receiving, active.ServeReplicas);
        Assert.Equal(!receiving, active.SendCatalog);
        var consumer = receiving ? panel : infobar;
        await PollAsync(consumer, ct).ConfigureAwait(false);
        Assert.Equal(["check", "sync", "replicate-v4"], consumer.Calls);
    }

    [Fact]
    public async Task SubscriptionDirectionsControlDeliveryIndependentlyOfProxyCatalog()
    {
        var ct = TestContext.Current.CancellationToken;
        using var panel = new Node("panel", "subscriptions", "proxy");
        using var infobar = new Node("infobar", "subscriptions", "proxy");
        await PairNodesAsync(panel, infobar, [new("subscriptions", "both"), new("proxy", "send")], ct)
            .ConfigureAwait(false);
        var fromPanel = new string('a', 43);
        var fromInfobar = new string('b', 43);
        panel.Documents = [PublicSubscription(fromPanel)];
        infobar.Documents = [PublicSubscription(fromInfobar)];
        Assert.Null((await panel.RefreshAsync(ct).ConfigureAwait(false)).Error);
        await AssertDeliveryAsync(200, 200).ConfigureAwait(false);

        await SetDirectionsAsync(receive: false, send: true).ConfigureAwait(false);
        var cutoff = DateTimeOffset.UtcNow.AddDays(1);
        Assert.Empty(await panel.Store.DueChecksAsync(cutoff, 1, ct).ConfigureAwait(false));
        Assert.Empty(await panel.Store.DueExchangesAsync(cutoff, 1, ct).ConfigureAwait(false));
        Assert.Equal(404, (await ReadSubscriptionAsync(panel, fromInfobar, ct).ConfigureAwait(false)).Status);
        var received = await infobar.RefreshAsync(ct).ConfigureAwait(false);
        Assert.Null(received.Error);
        Assert.Contains(received.Catalogs, item => item.Role == "proxy" && item.Available);
        Assert.Contains(received.Catalogs, item => item.Role == "subscriptions" && item.Available);
        await AssertDeliveryAsync(404, 200).ConfigureAwait(false);

        await SetDirectionsAsync(receive: true, send: false).ConfigureAwait(false);
        Assert.Equal(infobar.Id, Assert.Single(await panel.Store.DueChecksAsync(cutoff, 1, ct).ConfigureAwait(false)));
        Assert.Equal(infobar.Id, Assert.Single(await panel.Store.DueExchangesAsync(cutoff, 1, ct).ConfigureAwait(false)));
        var incoming = await panel.RefreshAsync(ct).ConfigureAwait(false);
        Assert.Null(incoming.Error);
        Assert.Equal("subscriptions", Assert.Single(incoming.Catalogs).Role);
        await AssertDeliveryAsync(200, 404).ConfigureAwait(false);

        await SetDirectionsAsync(receive: false, send: false).ConfigureAwait(false);
        var proxyOnly = await infobar.RefreshAsync(ct).ConfigureAwait(false);
        Assert.Null(proxyOnly.Error);
        Assert.Contains(proxyOnly.Catalogs, item => item.Role == "proxy" && item.Available);
        Assert.DoesNotContain(proxyOnly.Catalogs, item => item.Role == "subscriptions" && item.Available);
        await AssertDeliveryAsync(404, 404).ConfigureAwait(false);

        await SetDirectionsAsync(receive: true, send: true).ConfigureAwait(false);
        Assert.Null((await panel.RefreshAsync(ct).ConfigureAwait(false)).Error);
        await AssertDeliveryAsync(200, 200).ConfigureAwait(false);

        async Task SetDirectionsAsync(bool receive, bool send)
        {
            Assert.True(await panel.UpdateAsync(role => role.Role == "subscriptions"
                ? role with { ReceiveEnabled = receive, SendCatalog = send } : role, ct).ConfigureAwait(false));
        }

        async Task AssertDeliveryAsync(int panelStatus, int infobarStatus)
        {
            Assert.Equal(panelStatus, (await ReadSubscriptionAsync(panel, fromInfobar, ct).ConfigureAwait(false)).Status);
            Assert.Equal(infobarStatus, (await ReadSubscriptionAsync(infobar, fromPanel, ct).ConfigureAwait(false)).Status);
        }

        static FederationReplicaDocument PublicSubscription(string token)
        {
            var profile = new FederationPublicProfile(1, Curve25519.Create().PublicKey, Curve25519.Create().PublicKey,
                "vpn.example.test", 443, ["10.0.0.2/32"], ["0.0.0.0/0"], [], 1330, 25);
            return new FederationReplicaDocument(Base64Url.EncodeToString(RefreshTokenStore.Fingerprint(token)),
                PublicProfiles: [profile]);
        }
    }

    [Fact]
    public async Task PausingSubscriptionsKeepsOtherIncomingRolesScheduled()
    {
        var ct = TestContext.Current.CancellationToken;
        using var panel = new Node("panel", "subscriptions", "proxy");
        using var infobar = new Node("infobar", "subscriptions", "proxy");
        await PairNodesAsync(panel, infobar, [new("subscriptions", "both"), new("proxy", "receive")], ct)
            .ConfigureAwait(false);
        Assert.True(await panel.UpdateAsync(role => role.Role == "subscriptions"
            ? role with { ReceiveEnabled = false, SendCatalog = false, PublishToClients = false } : role, ct).ConfigureAwait(false));
        await PollAsync(panel, ct).ConfigureAwait(false);
        Assert.Equal(["check", "sync"], panel.Calls);
        var state = (await panel.Store.FindExchangeAsync(infobar.Id, ct).ConfigureAwait(false))!;
        Assert.True(state.Link.Enabled);
        Assert.True(state.Policy.AutomaticRefresh);
        Assert.Equal("proxy", Assert.Single(panel.Sync.Answer(state).Exchange.Catalogs).Role);
        Assert.Null(state.Error);
    }

    [Fact]
    public async Task ResumingOneDirectionOfALegacyDisabledLinkKeepsAllOthersOff()
    {
        var ct = TestContext.Current.CancellationToken;
        using var panel = new Node("panel", "subscriptions", "updates");
        using var infobar = new Node("infobar", "subscriptions", "updates");
        await PairNodesAsync(panel, infobar, [new("subscriptions", "both"), new("updates", "both")], ct)
            .ConfigureAwait(false);
        var original = (await panel.Store.FindExchangeAsync(infobar.Id, ct).ConfigureAwait(false))!;
        Assert.True(await panel.Store.SetEnabledAsync(infobar.Id, original.Peer.PairedUtc, false, ct).ConfigureAwait(false));
        var paused = (await panel.Store.FindExchangeAsync(infobar.Id, ct).ConfigureAwait(false))!;
        Assert.False(paused.Link.Enabled);
        Assert.All(paused.Policy.Roles, role =>
        {
            Assert.False(role.SendCatalog);
            Assert.False(role.ReceiveCatalog);
        });
        var requested = paused.Policy with
        {
            Roles = [.. paused.Policy.Roles.Select(role => role.Role == "subscriptions" ? role with { ReceiveEnabled = true } : role)],
        };
        Assert.True(await panel.Store.SetPeerPolicyAsync(infobar.Id, original.Credentials!.LinkId, requested, ct)
            .ConfigureAwait(false));
        var resumed = (await panel.Store.FindExchangeAsync(infobar.Id, ct).ConfigureAwait(false))!;
        Assert.True(resumed.Link.Enabled);
        Assert.All(resumed.Policy.Roles, role => Assert.False(role.SendCatalog));
        Assert.Equal("subscriptions", Assert.Single(resumed.Policy.Roles, role => role.ReceiveCatalog).Role);
        Assert.Equal("subscriptions", Assert.Single((await panel.RefreshAsync(ct).ConfigureAwait(false)).Catalogs).Role);
    }
}
