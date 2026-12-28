using AmneziaGeo.Server.Api.Clients;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Routing.Route;
using AmneziaGeo.Server.Routing.Template;

namespace AmneziaGeo.Server.Tests;

public sealed class ClientRoutingRevisionTests
{
    [Fact]
    public void ChangesTheRevisionOnlyForClientsMatchingTheEditedRule()
    {
        var endpoint = ConfigDefaults.Fresh("awg0");
        var named = new TunnelClient { Name = "selected" };
        var other = named with { Name = "other" };
        var rule = new RouteRule { Name = "path", Clients = [named.Name.ToUpperInvariant()], Inbounds = [endpoint.Name] };
        var original = Plan(rule);
        var revised = Plan(rule with { SourcePorts = ["443"] });

        Assert.NotEqual(original.Of(named, endpoint), revised.Of(named, endpoint));
        Assert.Equal(original.Of(other, endpoint), revised.Of(other, endpoint));
        Assert.Equal(original.Of(named, endpoint with { Name = "awg1" }), revised.Of(named, endpoint with { Name = "awg1" }));
        Assert.Equal(original.Of(named, endpoint), Plan(rule with { Name = "renamed", UpdatedUtc = DateTimeOffset.UtcNow }).Of(named, endpoint));
    }

    [Fact]
    public void IncludesOrderedRulesAndAddressChanges()
    {
        var endpoint = ConfigDefaults.Fresh("awg0");
        var client = new TunnelClient { Name = "peer", Address = ["10.8.0.2/32"] };
        var direct = new RouteRule { Name = "direct", Action = RouteAction.Direct };
        var block = new RouteRule { Name = "block", Action = RouteAction.Block };
        var before = Plan(direct, block);

        Assert.NotEqual(before.Of(client, endpoint), Plan(block, direct).Of(client, endpoint));
        Assert.NotEqual(before.Of(client, endpoint), before.Of(client with { Address = ["10.8.0.3/32"] }, endpoint));
        Assert.NotEqual(before.Of(client, endpoint), before.Of(client, endpoint with { Host = "vpn.example" }));
    }

    [Fact]
    public void IncludesChangesToPresetsAssignedToThePeer()
    {
        var endpoint = ConfigDefaults.Fresh("awg0");
        var client = new TunnelClient { Name = "peer", TemplateId = 1 };
        var template = new ClientTemplate { Id = 1, Name = "assigned", Presets = [1] };
        var preset = new RoutingPreset { Id = 1, Uid = "list", Name = "preset" };
        var plan = new RoutePlan([], []);
        var before = new ClientRoutingRevision(plan, [template], [preset]);
        var after = new ClientRoutingRevision(plan, [template], [preset with { Full = true }]);

        Assert.NotEqual(before.Of(client, endpoint), after.Of(client, endpoint));
        var unrelated = client with { TemplateId = null };
        Assert.Equal(before.Of(unrelated, endpoint), after.Of(unrelated, endpoint));
    }

    private static ClientRoutingRevision Plan(params RouteRule[] rules) => new(
        new RoutePlan(rules.Select(rule => new RouteLeg(rule, RouteExit.None, [], [], [], [], [], null)).ToArray(), []), [], []);
}
