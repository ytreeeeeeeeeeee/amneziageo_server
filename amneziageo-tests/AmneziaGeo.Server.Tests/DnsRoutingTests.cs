using System.Net;
using System.Text.Json;
using AmneziaGeo.Server.Api.Dns;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Geo;
using AmneziaGeo.Server.Routing.Balance;
using AmneziaGeo.Server.Routing.Dns;
using AmneziaGeo.Server.Routing.Outbound;
using AmneziaGeo.Server.Routing.Probe;
using AmneziaGeo.Server.Routing.Route;

namespace AmneziaGeo.Server.Tests;

public sealed class DnsRoutingTests
{
    private static readonly DnsSettings Settings = DnsDefaults.Settings;

    private static readonly AwgOutboundConfig First = new() { Name = "first", Mark = 0xA601 };

    private static readonly AwgOutboundConfig Second = new() { Name = "second", Mark = 0xA602 };

    [Fact]
    public void ExternalInterfaceDnsUsesItsRoutingMarkAndOnlySupportedServers()
    {
        var outbound = new InterfaceOutboundConfig { Name = "exit", Device = "tt-exit", Ipv4 = true, Mark = First.Mark };
        var criterion = Criterion(1, "192.0.2.53") with { Dns = ["192.0.2.53", "2001:db8::53"] };
        var rule = WithRules(Rule(outbound.Name), criterion);
        var selected = DnsRouting.Select(Plan([rule], [outbound]), "example.test");

        Assert.Equal(outbound.Mark, selected.Way.Mark);
        Assert.Equal(["192.0.2.53"], selected.Servers);
        Assert.Empty(selected.Device);
    }

    [Fact]
    public async Task AFailedIpv4ResolverTriesTheIpv6PathOfTheSamePolicy()
    {
        var ipv4 = new InterfaceOutboundConfig { Name = "exit4", Device = "tt-exit4", Ipv4 = true, Mark = First.Mark };
        var ipv6 = new InterfaceOutboundConfig { Name = "exit6", Device = "tt-exit6", Ipv6 = true, Mark = Second.Mark };
        var group = new Balancer { Name = "both", Members = [ipv4.Name, ipv6.Name] };
        var criterion = Criterion(1, "192.0.2.53") with { Dns = ["192.0.2.53", "2001:db8::53"] };
        var rule = WithRules(Rule(group.Name), criterion);
        var plan = Plan([rule], [ipv4, ipv6], [group]);
        var attempted = new List<string>();
        using var routes = new DnsRoutes(() => plan, (servers, mark) =>
        {
            attempted.Add(Assert.Single(servers));
            return mark == ipv4.Mark ? new ProbeBook(() => null) : new Book("192.0.2.7");
        });

        var answer = await routes.AskAsync(DnsBuilder.Question(1, "example.test"), false, CancellationToken.None);

        Assert.Equal("192.0.2.7", Address(answer));
        Assert.Equal(["192.0.2.53", "2001:db8::53"], attempted);
        Assert.Equal(ipv4.Name, Assert.Single(routes.Failures).Outbound);
    }

    [Theory]
    [InlineData("10.8.0.2", 700033915u)]
    [InlineData("10.8.0.3", 911941037u)]
    [InlineData("192.0.2.7", 677970960u)]
    [InlineData("2001:db8::2", 467714024u)]
    [InlineData("2001:db8::3", 485627123u)]
    [InlineData("fd00::1234", 563352609u)]
    public void StickyHashMatchesKernelReferenceVectors(string address, uint expected)
    {
        Assert.Equal(expected, DnsSticky.Hash(IPAddress.Parse(address).GetAddressBytes(), 2654435761u));
    }

    [Fact]
    public void TheRegisteredClientSuppliesTheInboundContext()
    {
        var plan = Plan([Rule() with { Inbounds = ["awg1"] }, Rule("second", 2)]) with
        {
            DnsOrigins = [new DnsOrigin(IPNetwork.Parse("10.8.0.2/32"), "awg1")],
        };
        using var routes = new DnsRoutes(() => plan);

        Assert.Equal(["9.9.9.9"], routes.Select("example.test", IPAddress.Parse("10.8.0.2")).Servers);
        Assert.Equal(["8.8.8.8"], routes.Select("example.test").Servers);
    }

    [Fact]
    public void AnAmbiguousClientAddressDoesNotGuessTheInbound()
    {
        var plan = Plan([Rule() with { Inbounds = ["awg1"] }, Rule("second", 2)]) with
        {
            DnsOrigins =
            [
                new DnsOrigin(IPNetwork.Parse("10.8.0.2/32"), "awg1"),
                new DnsOrigin(IPNetwork.Parse("10.8.0.2/32"), "awg2"),
            ],
        };
        using var routes = new DnsRoutes(() => plan);

        Assert.Equal(["8.8.8.8"], routes.Select("example.test", IPAddress.Parse("10.8.0.2")).Servers);
    }

    [Theory]
    [InlineData("10.8.0.0/24", "10.8.0.2/32", "10.8.0.2")]
    [InlineData("2001:db8::/32", "2001:db8::2/128", "2001:db8::2")]
    [InlineData("0.0.0.0/0", "10.8.0.2/32", "::ffff:10.8.0.2")]
    public void OverlappingOriginsStayAmbiguousWhenThePlanChanges(string broad, string host, string ip)
    {
        var parent = IPNetwork.Parse(broad);
        var exact = IPNetwork.Parse(host);
        var address = IPAddress.Parse(ip);
        var plan = Plan([Rule() with { Inbounds = ["awg1"] }, Rule("second", 2)]) with
        {
            DnsOrigins = [new DnsOrigin(parent, "awg1"), new DnsOrigin(exact, "awg1")],
        };
        using var routes = new DnsRoutes(() => plan);

        var unique = routes.Select("example.test", address);
        Assert.Equal(["9.9.9.9"], unique.Servers);

        plan = plan with { DnsOrigins = [new DnsOrigin(parent, "awg1"), new DnsOrigin(exact, "awg2")] };
        var ambiguous = routes.Select("example.test", address);
        var explicitInterface = routes.Select("example.test", address, "awg1");
        Assert.Equal(["8.8.8.8"], ambiguous.Servers);
        Assert.Equal(["9.9.9.9"], explicitInterface.Servers);
    }

    [Fact]
    public void ADirectEntryUsesItsRulesDnsThroughTheHost()
    {
        var selected = DnsRouting.Select(Plan([Rule() with { Action = RouteAction.Direct }]), "example.test");

        Assert.Equal(["9.9.9.9"], selected.Servers);
        Assert.Equal(0u, selected.Way.Mark);
    }

    [Fact]
    public void TemplateSystemAndLinkedDnsUseTheirOwnPaths()
    {
        var link = First with
        {
            Id = 42, Kind = OutboundKind.Wg, Dns = ["10.1.0.1"], Address = ["10.1.0.2/32"],
        };
        var plan = Plan([Rule()], [link]) with { HostDns = ["127.0.0.53"] };

        var system = DnsRouting.ForSystem(plan);
        var remote = DnsRouting.ForLinked(plan, link.Id);

        Assert.Equal(DnsWay.Host, system.Way);
        Assert.Equal(["127.0.0.53"], system.Servers);
        Assert.Equal(link.Mark, remote.Way.Mark);
        Assert.Equal(link.Name, remote.Device);
        Assert.Equal(link.Address, remote.SourceAddresses);
        Assert.Equal(link.Dns, remote.Servers);
        Assert.Equal("unknown-outbound", DnsRouting.ForLinked(plan, 100).Way.Fault?.Code);
    }

    [Theory]
    [InlineData(BalanceStrategy.Round)]
    [InlineData(BalanceStrategy.Sticky)]
    public void ABalancerUsesTheRulesDnsForItsSelectedMember(string strategy)
    {
        var balancer = new Balancer { Id = 1, Name = "mix", Strategy = strategy, Members = ["first", "second"] };
        var criterion = Criterion(1, "9.9.9.9") with
        {
            DnsMembers = new Dictionary<string, IReadOnlyList<string>> { ["second"] = ["8.8.8.8"] },
        };
        var plan = Plan([WithRules(Rule("mix"), criterion)], balancers: [balancer]);
        foreach (var turn in Enumerable.Range(0, 8))
        {
            var selected = DnsRouting.Select(plan, "example.test", IPAddress.Parse($"10.8.0.{turn + 2}"), turn: turn);
            Assert.Equal(selected.Way.Outbound == "second" ? ["8.8.8.8"] : new[] { "9.9.9.9" }, selected.Servers);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARenamedObjectKeepsResolvingFromTheUpdatedPlanWithoutRestart(bool balancer)
    {
        var name = balancer ? "mix" : "first";
        var plan = Plan([Rule(name)], balancers: [new Balancer { Name = "mix", Members = ["first", "second"] }]);
        using var routes = new DnsRoutes(() => plan, (servers, _) => new Book(servers[0]));
        Assert.Null(routes.Select("example.test").Way.Fault);
        var changed = plan.Legs[0].Rule with { Outbound = "renamed" };
        plan = balancer
            ? Plan([changed], balancers: [new Balancer { Name = "renamed", Members = ["first", "second"] }])
            : Plan([changed], [First with { Name = "renamed" }, Second]);

        var chosen = routes.Select("example.test");
        Assert.Null(chosen.Way.Fault);
        Assert.Equal(First.Mark, chosen.Way.Mark);
        Assert.Equal(["9.9.9.9"], chosen.Servers);
        Assert.NotNull(await routes.ForRule(new DnsWarmName(1, "example.test"))
            .AskAsync(DnsBuilder.Question(1, "example.test"), false, CancellationToken.None).ConfigureAwait(false));
    }

    [Fact]
    public void UnmatchedNamesAndMissingPlansAreClosed()
    {
        Assert.Equal("no-dns-rule", DnsRouting.Select(Plan([Rule()]), "other.test").Way.Fault?.Code);
        Assert.Equal("no-dns-rule", DnsRouting.Select(null, "example.test").Way.Fault?.Code);
    }

    [Fact]
    public void ABlockedEntryDoesNotSendDnsThroughAnotherEntry()
    {
        var plan = Plan([Rule() with { Action = RouteAction.Block }, Rule("second", 2)]);
        var selected = DnsRouting.Select(plan, "example.test");

        Assert.Equal("dns-blocked", selected.Way.Fault?.Code);
        Assert.Empty(selected.Servers);
        Assert.Null(selected.Way.Mark);
    }

    [Fact]
    public void TheFirstMatchingEntrySuppliesTheRuleAndPath()
    {
        var selected = DnsRouting.Select(Plan([Rule(), Rule("second", 2)]), "example.test");

        Assert.Equal(["9.9.9.9"], selected.Servers);
        Assert.Equal(First.Mark, selected.Way.Mark);
    }

    [Fact]
    public void ASelectedRuleWithoutDnsDoesNotContinueIntoAnotherEntry()
    {
        var empty = WithRules(Rule(), Criterion(1, "") with { Dns = [] });
        var selected = DnsRouting.Select(Plan([empty, Rule("second", 2)]), "example.test");

        Assert.Equal("no-rule-dns", selected.Way.Fault?.Code);
        Assert.Empty(selected.Servers);
        Assert.Null(selected.Way.Mark);
    }

    [Theory]
    [InlineData("client")]
    [InlineData("inbound")]
    public void AConditionNotSatisfiedByTheDnsContextCannotSelectAnEntry(string condition)
    {
        var first = condition switch
        {
            "client" => Rule() with { Clients = ["anna"] },
            "inbound" => Rule() with { Inbounds = ["awg1"] },
            _ => Rule() with { Inbounds = ["awg1"] },
        };
        var clients = new[] { new TunnelClient { Name = "anna", Address = ["10.8.0.2/32"] } };
        var plan = Plan([first, Rule("second", 2)], clients: clients);

        Assert.Equal(["8.8.8.8"], DnsRouting.Select(plan, "example.test").Servers);
    }

    [Theory]
    [InlineData("port")]
    [InlineData("source-port")]
    [InlineData("protocol")]
    public void DnsIgnoresPortAndProtocolFiltersWhileTrafficKeepsThem(string condition)
    {
        var first = condition switch
        {
            "port" => Rule() with { Ports = ["443"] },
            "source-port" => Rule() with { SourcePorts = ["12345"] },
            _ => Rule() with { Protocol = RouteProtocol.Tcp },
        };
        var plan = Plan([first, Rule("second", 2)]);
        var dns = DnsRouting.Select(plan, "example.test");
        var traffic = RouteProbe.Test(plan, new RouteQuery
        {
            Name = "example.test",
            Addresses = [IPAddress.Parse("203.0.113.17")],
            Inbound = "awg1",
            Port = 80,
            SourcePort = 5555,
            Protocol = RouteProtocol.Udp,
        }, (_, _) => true);

        Assert.Equal(["9.9.9.9"], dns.Servers);
        Assert.Equal(First.Mark, dns.Way.Mark);
        Assert.Equal(2, traffic.Leg!.Rule.Id);
        Assert.Equal(Second.Mark, traffic.Leg.Mark);
    }

    [Theory]
    [InlineData(RouteProtocol.Udp, false, false)]
    [InlineData(RouteProtocol.Tcp, false, false)]
    [InlineData(RouteProtocol.Any, true, false)]
    [InlineData(RouteProtocol.Any, false, true)]
    public void TransportFiltersWithoutTargetsOnlyMatchTraffic(
        string protocol,
        bool filterPort,
        bool filterSourcePort)
    {
        var filtered = new RouteRule
        {
            Id = 1,
            Name = "filtered",
            Outbound = First.Name,
            Protocol = protocol,
            Ports = filterPort ? ["443"] : [],
            SourcePorts = filterSourcePort ? ["12345"] : [],
            Dns = ["9.9.9.9"],
        };
        var fallback = Rule("second", 2);
        var plan = Plan([filtered, fallback]);
        var dns = DnsRouting.Select(plan, "example.test");
        var destination = IPAddress.Parse("203.0.113.17");
        var query = new RouteQuery
        {
            Addresses = [destination],
            Inbound = "awg1",
            Protocol = protocol == RouteProtocol.Any ? RouteProtocol.Tcp : protocol,
            Port = 443,
            SourcePort = 12345,
        };
        var traffic = RouteProbe.Test(plan, query, (_, _) => false);

        Assert.Equal(Second.Mark, dns.Way.Mark);
        Assert.Equal(filtered.Id, traffic.Leg!.Rule.Id);
    }

    [Theory]
    [InlineData(DnsRecordType.A, false)]
    [InlineData(DnsRecordType.Aaaa, false)]
    [InlineData(DnsRecordType.A, true)]
    [InlineData(DnsRecordType.Aaaa, true)]
    public async Task UdpBalancerDoesNotReplaceSystemDns(
        DnsRecordType type,
        bool stream)
    {
        var member = First with { Dns = ["10.8.0.1"] };
        var balancer = new Balancer { Name = "bor", Members = [member.Name] };
        var all = new TrafficRule { Id = 1, Name = "all", DnsMode = TrafficDnsMode.Default };
        var udp = new RouteRule
        {
            Id = 1, Name = "bor-udp", Protocol = RouteProtocol.Udp, Outbound = balancer.Name, Criteria = [all],
        };
        var direct = new RouteRule
        {
            Id = 2, Name = "direct", Action = RouteAction.Direct, Position = 2, Criteria = [all with { Id = 2 }],
        };
        var plan = Plan([udp, direct], [member], [balancer]) with { HostDns = ["127.0.0.53"] };
        var local = new Book("192.0.2.1");
        var remote = new Book("192.0.2.2");
        using var routes = new DnsRoutes(() => plan, (servers, mark) =>
            mark == 0 && servers is ["127.0.0.53"] ? local : remote);
        var question = DnsBuilder.Question(1, "other.test", type);

        var answer = await routes.AskAsync(question, stream, CancellationToken.None).ConfigureAwait(false);

        Assert.NotNull(answer);
        Assert.Equal(1, local.Calls);
        Assert.Equal(0, remote.Calls);
        await routes.CheckAppliedAsync(plan, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(0, remote.Calls);

        var destination = IPAddress.Parse("192.0.2.1");
        var query = new RouteQuery { Addresses = [destination], Inbound = "awg1", Port = 443, Protocol = RouteProtocol.Udp };
        var tcp = query with { Protocol = RouteProtocol.Tcp };
        var datagram = RouteProbe.Test(plan, query, (_, _) => false);
        var connection = RouteProbe.Test(plan, tcp, (_, _) => false);

        Assert.Equal(udp.Id, datagram.Leg!.Rule.Id);
        Assert.Equal(direct.Id, connection.Leg!.Rule.Id);
    }

    [Fact]
    public void FilteredEmptyCriterionDoesNotHideAnExplicitDomain()
    {
        var empty = Criterion(1, "4.4.4.4") with { Targets = [] };
        var named = Criterion(2, "9.9.9.9");
        var filtered = Rule() with { Protocol = RouteProtocol.Udp };
        var entry = WithRules(filtered, empty, named);
        var fallback = new RouteRule
        {
            Id = 3, Name = "fallback", Position = 3, Outbound = Second.Name, Dns = ["8.8.8.8"],
        };
        var plan = Plan([entry, fallback]);

        var explicitName = DnsRouting.Select(plan, "example.test");
        var other = DnsRouting.Select(plan, "other.test");

        Assert.Equal(named.Dns, explicitName.Servers);
        Assert.Equal(Second.Mark, other.Way.Mark);
    }

    [Theory]
    [InlineData("10.8.0.7", "10.8.0.2/24")]
    [InlineData("2001:db8::7", "2001:db8::2/64")]
    public void ClientAndInboundConditionsAreAppliedTogether(string address, string range)
    {
        var plan = Plan([Rule() with { Clients = ["anna"], Inbounds = ["awg1"] }, Rule("second", 2)],
            clients: [new TunnelClient { Name = "anna", Address = [range] }]);

        var chosen = DnsRouting.Select(plan, "example.test", IPAddress.Parse(address), "awg1");
        var different = DnsRouting.Select(plan, "example.test", IPAddress.Parse(address), "awg2");

        Assert.Equal(["9.9.9.9"], chosen.Servers);
        Assert.Equal(["8.8.8.8"], different.Servers);
    }

    [Fact]
    public void AnIpOnlyRuleCannotClaimAnUnresolvedName()
    {
        var first = WithRules(Rule(), Criterion(1, "9.9.9.9") with { Targets = ["192.0.2.0/24"] });

        Assert.Equal(["8.8.8.8"], DnsRouting.Select(Plan([first, Rule("second", 2)]), "example.test").Servers);
    }

    [Fact]
    public void DifferentReusableRulesSelectTheirOwnDnsOnOneEntry()
    {
        var video = Criterion(1, "4.4.4.4") with { Targets = ["video.test"] };
        var other = Criterion(2, "8.8.4.4");
        var entry = WithRules(Rule(), video, other);
        var plan = Plan([entry]);

        Assert.Equal(["4.4.4.4"], DnsRouting.Select(plan, "www.video.test").Servers);
        Assert.Equal(["8.8.4.4"], DnsRouting.Select(plan, "example.test").Servers);
        Assert.Equal(First.Mark, DnsRouting.Select(plan, "www.video.test").Way.Mark);
        Assert.Equal("no-dns-rule", DnsRouting.Select(plan, "unmatched.test").Way.Fault?.Code);
    }

    [Fact]
    public void OverlappingRulesFollowTheOrderOfTheEntryReferences()
    {
        var one = Criterion(1, "4.4.4.4");
        var two = Criterion(2, "8.8.4.4");

        Assert.Equal(two.Dns, DnsRouting.Select(Plan([WithRules(Rule(), two, one)]), "example.test").Servers);
    }

    [Fact]
    public void AnEmptyExplicitDnsRuleDoesNotSkipToAnotherMatchingRule()
    {
        var noDns = Criterion(1, "") with { Dns = [] };
        var fallback = Criterion(2, "4.4.4.4");

        Assert.Equal("no-rule-dns", DnsRouting.Select(Plan([WithRules(Rule(), noDns, fallback)]), "example.test").Way.Fault?.Code);
    }

    [Fact]
    public void AnExplicitCatchAllRuleMatchesNamesOutsideTheOtherRules()
    {
        var named = Criterion(1, "4.4.4.4");
        var fallback = Criterion(2, "8.8.4.4") with { Targets = [] };
        var plan = Plan([WithRules(Rule(), named, fallback)]);

        Assert.False(plan.Legs[0].Rule.HasTargets);
        Assert.Equal(named.Dns, DnsRouting.Select(plan, "example.test").Servers);
        Assert.Equal(fallback.Dns, DnsRouting.Select(plan, "different.test").Servers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANamedRuleWithACatchAllKeepsDnsPoliciesAndMatchesEveryDestination(bool byClient)
    {
        var named = Criterion(1, "9.9.9.9");
        var fallback = Criterion(2, "8.8.8.8") with { Targets = [] };
        var entry = WithRules(Rule(), named, fallback) with { Clients = byClient ? ["anna"] : [] };
        var plan = Plan([entry], clients: [new TunnelClient { Name = "anna", Address = ["10.8.0.2/32", "fd00::2/128"] }]);
        var leg = plan.Legs[0];
        var lines = RouteRuleset.Lines(leg);

        Assert.True(leg.IsLive);
        Assert.False(leg.Rule.HasTargets);
        Assert.True(DnsNeed.Of(plan, false));
        Assert.Equal(byClient ? 2 : 1, lines.Count(line => !line.Contains(" daddr ", StringComparison.Ordinal)));
        foreach (var address in new[] { "203.0.113.71", "2001:db8::71" })
        {
            var verdict = RouteProbe.Test(plan, new RouteQuery
            {
                Addresses = [IPAddress.Parse(address)],
                Sources = [IPAddress.Parse("10.8.0.2"), IPAddress.Parse("fd00::2")],
                Inbound = "awg1",
                Port = 1234,
            }, (_, _) => false);

            Assert.Equal(RouteProbe.Out, verdict.Verdict);
            Assert.Equal(entry.Id, verdict.Leg!.Rule.Id);
        }
        Assert.Equal(named.Dns, DnsRouting.Select(plan, "example.test", IPAddress.Parse("10.8.0.2")).Servers);
        Assert.Equal(fallback.Dns, DnsRouting.Select(plan, "outside.test", IPAddress.Parse("10.8.0.2")).Servers);
    }

    [Fact]
    public void AnEntryKeepsSixtyFourMigratedRulesAndItsDnsFallback()
    {
        var rules = Enumerable.Range(1, 64).Select(id => Criterion(id, "9.9.9.9") with
        {
            Targets = [$"part{id}.test"],
        }).Append(Criterion(65, "8.8.8.8") with { Targets = [] }).ToArray();
        var plan = Plan([WithRules(Rule(), rules)]);

        Assert.True(plan.Legs[0].IsLive);
        Assert.Equal(["9.9.9.9"], DnsRouting.Select(plan, "part64.test").Servers);
        Assert.Equal(["8.8.8.8"], DnsRouting.Select(plan, "outside.test").Servers);
    }

    [Fact]
    public void CombinedReusableRulesKeepMoreThanOneLegacyGroupOfTargets()
    {
        var one = Criterion(1, "9.9.9.9") with
        {
            Targets = [.. Enumerable.Range(0, 600).Select(id => $"one{id}.test")],
        };
        var two = Criterion(2, "8.8.8.8") with
        {
            Targets = [.. Enumerable.Range(0, 600).Select(id => $"two{id}.test")],
        };
        var plan = Plan([WithRules(Rule(), one, two)]);

        Assert.True(plan.Legs[0].IsLive);
        Assert.Equal(1200, plan.Legs[0].Domains.Count);
        Assert.Equal(two.Dns, DnsRouting.Select(plan, "two599.test").Servers);
    }

    [Fact]
    public void EveryPreviouslyAcceptedResolverAddressIsRetained()
    {
        var servers = Enumerable.Range(1, 12).Select(id => $"192.0.2.{id}").ToArray();
        var criterion = Criterion(1, "") with { Dns = servers };
        var plan = Plan([WithRules(Rule(), criterion)]);

        Assert.True(plan.Legs[0].IsLive);
        Assert.Equal(servers, DnsRouting.Select(plan, "example.test").Servers);
        Assert.Equal("bad-dns", RouteRules.Check(criterion with { Dns = [.. servers, "unresolved.test"] })?.Code);
    }

    [Fact]
    public void AReusableDefaultRouteInheritsTheServerOfEachHandlingEntry()
    {
        var route = Criterion(10, "4.4.4.4") with { DnsMode = TrafficDnsMode.Default };
        var servers = new[]
        {
            First with { Kind = OutboundKind.Wg, Address = ["10.44.0.1/32"], Dns = ["9.9.9.9"] },
            Second with { Kind = OutboundKind.Wg, Address = ["10.45.0.1/32"], Dns = ["8.8.8.8"] },
        };
        foreach (var server in servers)
        {
            var selected = DnsRouting.Select(Plan([WithRules(Rule(server.Name), route)], servers), "example.test");

            Assert.Equal(server.Dns, selected.Servers);
            Assert.Equal(server.Mark, selected.Way.Mark);
            Assert.Equal(server.Name, selected.Device);
            Assert.Equal(server.Address, selected.SourceAddresses);
        }
    }

    [Fact]
    public void ADefaultBalancerUsesItsOwnServersAndTheSelectedMembersPath()
    {
        var route = Criterion(1, "") with { DnsMode = TrafficDnsMode.Default, Dns = [] };
        var balancer = new Balancer { Name = "mix", Members = ["first", "second"], Strategy = BalanceStrategy.Round, Dns = ["4.4.4.4"] };
        var servers = new[]
        {
            First with { Kind = OutboundKind.Wg, Address = ["10.44.0.1/32"], Dns = ["9.9.9.9"] },
            Second with { Kind = OutboundKind.Wg, Address = ["10.45.0.1/32"], Dns = ["8.8.8.8"] },
        };
        var plan = Plan([WithRules(Rule("mix"), route)], servers, [balancer]);

        foreach (var turn in new[] { 0, 1 })
        {
            var selected = DnsRouting.Select(plan, "example.test", turn: turn);

            Assert.Equal(balancer.Dns, selected.Servers);
            Assert.Equal(servers[turn].Name, selected.Device);
            Assert.Equal(servers[turn].Address, selected.SourceAddresses);
        }
    }

    [Fact]
    public void ADefaultBalancerWithoutAnOverrideFollowsItsLiveMembersDns()
    {
        var route = Criterion(1, "") with { DnsMode = TrafficDnsMode.Default, Dns = [] };
        var balancer = new Balancer { Name = "mix", Members = ["first", "second"] };
        var servers = new[] { First with { Dns = ["9.9.9.9"] }, Second with { Dns = ["8.8.8.8"] } };
        var plan = Plan([WithRules(Rule("mix"), route)], servers, [balancer]);
        var before = DnsRouting.Select(plan, "example.test");
        var after = DnsRouting.Select(plan with { Ways = plan.Ways with { Alive = new HashSet<string> { "second" } } }, "example.test");

        Assert.Equal(servers[0].Dns, before.Servers);
        Assert.Equal(servers[1].Dns, after.Servers);
        Assert.NotEqual(before.Key, after.Key);
        Assert.Equal("no-live-member", DnsRouting.Select(plan with { Ways = plan.Ways with { Alive = new HashSet<string>() } }, "example.test").Way.Fault?.Code);
    }

    [Fact]
    public void DirectDefaultDnsUsesTheActualHostServersOrCloses()
    {
        var route = Criterion(1, "4.4.4.4") with { DnsMode = TrafficDnsMode.Default };
        var plan = Plan([WithRules(Rule() with { Action = RouteAction.Direct }, route)]);

        Assert.Equal("no-default-dns", DnsRouting.Select(plan, "example.test").Way.Fault?.Code);
        var selected = DnsRouting.Select(plan with { HostDns = ["192.0.2.53"] }, "example.test");
        Assert.Equal(["192.0.2.53"], selected.Servers);
        Assert.Equal(0u, selected.Way.Mark);
        Assert.Empty(selected.Device);
        Assert.Empty(selected.SourceAddresses);
    }

    [Theory]
    [InlineData("first")]
    [InlineData("mix")]
    public async Task SystemDnsUsesTheHostWhileTrafficKeepsItsLinkedPath(string outbound)
    {
        var link = First with { Kind = OutboundKind.Wg, Address = ["10.44.0.2/32"], Dns = ["10.44.0.1"] };
        var balancer = new Balancer { Name = "mix", Members = [link.Name], Dns = ["1.1.1.1"] };
        var criterion = Criterion(1, "") with { DnsMode = TrafficDnsMode.System, Dns = [] };
        var rule = WithRules(Rule(outbound), criterion);
        var plan = Plan([rule], [link], [balancer]) with { HostDns = ["127.0.0.53"] };
        var selected = DnsRouting.Select(plan, "example.test");

        Assert.Null(RouteRules.Check(criterion));
        Assert.Equal(link.Mark, Assert.Single(plan.Legs).Mark);
        Assert.Equal(DnsWay.Host, selected.Way);
        Assert.Equal(plan.HostDns, selected.Servers);
        Assert.Empty(selected.Device);
        Assert.Empty(selected.SourceAddresses);
        Assert.Equal(selected.Key, DnsRouting.Select(plan, "example.test", rule: rule.Id).Key);

        using var routes = new DnsRoutes(() => plan, (_, _) => new ProbeBook(() => null));
        await routes.CheckAppliedAsync(plan, CancellationToken.None).ConfigureAwait(false);
        var failure = Assert.Single(routes.Failures);
        Assert.Equal("system", failure.Source.Kind);
        Assert.Null(failure.Outbound);

        var missing = DnsRouting.Select(plan with { HostDns = [] }, "example.test");
        Assert.Equal("no-default-dns", missing.Way.Fault?.Code);
        Assert.Empty(missing.Servers);
    }

    [Fact]
    public void ALocalBalancerMemberUsesHostDnsWithoutTunnelBinding()
    {
        var route = Criterion(1, "") with { DnsMode = TrafficDnsMode.Default, Dns = [] };
        var balancer = new Balancer { Name = "mix", Members = ["first"] };
        var direct = LocalOutboundDefaults.Direct() with { Name = First.Name, Mark = First.Mark, Dns = [] };
        var plan = Plan([WithRules(Rule("mix"), route)], [direct], [balancer]) with { HostDns = ["192.0.2.53"] };
        var selected = DnsRouting.Select(plan, "example.test");

        Assert.Equal(plan.HostDns, selected.Servers);
        Assert.Equal(First.Mark, selected.Way.Mark);
        Assert.Empty(selected.Device);
    }

    [Fact]
    public void MissingDefaultDnsCannotSelectTheNextMatchingRoute()
    {
        var route = Criterion(1, "") with { DnsMode = TrafficDnsMode.Default, Dns = [] };
        var later = Criterion(2, "4.4.4.4");
        var server = First with { Kind = OutboundKind.Wg, Address = ["10.44.0.1/32"] };
        var plan = Plan([WithRules(Rule(), route, later)], [server]);
        var selected = DnsRouting.Select(plan, "example.test");

        Assert.Equal("no-default-dns", selected.Way.Fault?.Code);
        Assert.Empty(selected.Servers);
        Assert.Null(selected.Way.Mark);
    }

    [Fact]
    public void CustomDnsOverridesServerDefaultsAndKeepsTheSameInterface()
    {
        var server = First with { Kind = OutboundKind.Wg, Address = ["10.44.0.1/32"], Dns = ["1.1.1.1"] };
        var selected = DnsRouting.Select(Plan([WithRules(Rule(), Criterion(1, "9.9.9.9"))], [server]), "example.test");

        Assert.Equal(["9.9.9.9"], selected.Servers);
        Assert.Equal(server.Name, selected.Device);
        Assert.Equal(server.Address, selected.SourceAddresses);
        Assert.Equal("bad-dns-mode", RouteRules.Check(Criterion(2, "9.9.9.9") with { DnsMode = "preset" })?.Code);
    }

    [Fact]
    public void AChangedTunnelAddressChangesTheDnsConnectionScope()
    {
        var server = First with { Kind = OutboundKind.Wg, Address = ["10.44.0.1/32"] };
        var entry = Rule();
        var before = DnsRouting.Select(Plan([entry], [server]), "example.test");
        var after = DnsRouting.Select(Plan([entry], [server with { Address = ["10.44.0.2/32"] }]), "example.test");

        Assert.NotEqual(before.Key, after.Key);
    }

    [Fact]
    public void ADeadSelectedServerDoesNotFallBackToTheHost()
    {
        var plan = Plan([Rule(), Rule("second", 2)], alive: new HashSet<string> { "second" });
        var chosen = DnsRouting.Select(plan, "example.test");

        Assert.Equal("outbound-down", chosen.Way.Fault?.Code);
        Assert.Empty(chosen.Servers);
    }

    [Theory]
    [InlineData(OutboundKind.Wg)]
    [InlineData(OutboundKind.Ws)]
    public void ALinkedServerKeepsItsRouteAndDnsWhileItsInstalledPathMissesProbes(string kind)
    {
        var tunnel = First with
        {
            Kind = kind,
            Address = ["10.44.0.1/32", "fd00::44/128"],
            Dns = ["10.44.0.2", "fd00::45"],
        };
        var criterion = Criterion(1, "") with { DnsMode = TrafficDnsMode.Default, Dns = [] };
        var rule = WithRules(Rule(), criterion);
        var direct = Rule("second", 2) with { Action = RouteAction.Direct };
        var paths = new Dictionary<string, OutboundState> { [tunnel.Name] = Path(tunnel.Name, 2, 2) };
        var closed = new HashSet<string>();

        var degraded = Plan([rule, direct], [tunnel], alive: closed, paths: paths);
        var missing = Plan([rule, direct], [tunnel], alive: closed);
        var restored = Plan([rule, direct], [tunnel], alive: closed, paths: paths);
        var disabled = Plan([rule, direct], [tunnel with { IsEnabled = false }], alive: closed, paths: paths);

        foreach (var plan in new[] { degraded, restored })
        {
            var leg = plan.Legs[0];
            var selected = DnsRouting.Select(plan, "example.test");

            Assert.True(leg.IsLive);
            Assert.Equal([tunnel.Mark], leg.Exit.Marks);
            Assert.All(RouteRuleset.Lines(leg), line =>
                Assert.EndsWith("meta mark set 0xa601 return", line, StringComparison.Ordinal));
            Assert.Null(selected.Way.Fault);
            Assert.Equal(tunnel.Mark, selected.Way.Mark);
            Assert.Equal(tunnel.Name, selected.Device);
            Assert.Equal(tunnel.Address, selected.SourceAddresses);
            Assert.Equal(tunnel.Dns, selected.Servers);
        }

        foreach (var (plan, fault) in new[] { (missing, "outbound-down"), (disabled, "outbound-off") })
        {
            var leg = plan.Legs[0];
            var selected = DnsRouting.Select(plan, "example.test");

            Assert.True(leg.IsHeld);
            Assert.Equal(fault, leg.Fault?.Code);
            Assert.All(RouteRuleset.Lines(leg), line => Assert.EndsWith("drop", line, StringComparison.Ordinal));
            Assert.Equal(fault, selected.Way.Fault?.Code);
            Assert.Empty(selected.Servers);
        }
    }

    [Fact]
    public void ABalancerFailoverChangesTheRuleMemberServersAndTheCacheScope()
    {
        var balancer = new Balancer { Id = 1, Name = "mix", Members = ["first", "second"] };
        var criterion = Criterion(1, "9.9.9.9") with
        {
            DnsMembers = new Dictionary<string, IReadOnlyList<string>> { ["second"] = ["8.8.8.8"] },
        };
        var plan = Plan([WithRules(Rule("mix"), criterion)], balancers: [balancer]);
        var before = DnsRouting.Select(plan, "example.test");
        var after = DnsRouting.Select(plan with { Ways = plan.Ways with { Alive = new HashSet<string> { "second" } } }, "example.test");

        Assert.Equal(["9.9.9.9"], before.Servers);
        Assert.Equal(["8.8.8.8"], after.Servers);
        Assert.NotEqual(before.Key, after.Key);
    }

    [Theory]
    [InlineData(BalanceStrategy.Priority)]
    [InlineData(BalanceStrategy.Best)]
    [InlineData(BalanceStrategy.Round)]
    [InlineData(BalanceStrategy.Random)]
    [InlineData(BalanceStrategy.Sticky)]
    public void TheOnlyInstalledMemberKeepsTrafficAndDnsWhenItsProbeIsDown(string strategy)
    {
        var tunnel = First with { Kind = OutboundKind.Wg, Address = ["10.44.0.1/32"] };
        var balancer = new Balancer { Name = "mix", Members = [tunnel.Name, Second.Name], Strategy = strategy };
        var rule = Rule(balancer.Name);
        var direct = Rule("second", 2) with { Action = RouteAction.Direct };
        var paths = new Dictionary<string, OutboundState> { [tunnel.Name] = Path(tunnel.Name, 12) };
        var plan = Plan([rule, direct], [tunnel, Second with { IsEnabled = false }], [balancer],
            alive: new HashSet<string>(), paths: paths);
        var leg = plan.Legs[0];
        var selected = DnsRouting.Select(plan, "example.test", IPAddress.Parse("10.8.0.2"));

        Assert.True(leg.IsLive);
        Assert.Equal([tunnel.Mark], leg.Exit.Marks);
        Assert.All(RouteRuleset.Lines(leg), line => Assert.EndsWith("meta mark set 0xa601 return", line, StringComparison.Ordinal));
        Assert.Null(selected.Way.Fault);
        Assert.Equal(tunnel.Mark, selected.Way.Mark);
        Assert.Equal(tunnel.Name, selected.Device);
        Assert.Equal(tunnel.Address, selected.SourceAddresses);

        var closed = Plan([rule, direct], [tunnel, Second with { IsEnabled = false }], [balancer],
            alive: new HashSet<string>());
        Assert.False(closed.Legs[0].IsLive);
        var failed = DnsRouting.Select(closed, "example.test", IPAddress.Parse("10.8.0.2"));
        Assert.Equal("no-live-member", failed.Way.Fault?.Code);
        Assert.Empty(failed.Servers);
    }

    [Theory]
    [InlineData(9, 5, 12, "second")]
    [InlineData(9, 8, 12, "first")]
    [InlineData(3, 2, 10, "second")]
    public void DegradedPathsStillOfferOneMemberAndPreferClearlyLowerLoss(int firstMissed, int secondMissed, int attempts, string chosen)
    {
        var first = First with { Kind = OutboundKind.Wg, Probe = ProbeDefaults.Address };
        var second = Second with { Kind = OutboundKind.Wg, Probe = ProbeDefaults.Address };
        var balancer = new Balancer { Name = "mix", Members = [first.Name, second.Name] };
        var paths = new Dictionary<string, OutboundState>
        {
            [first.Name] = Path(first.Name, firstMissed, attempts),
            [second.Name] = Path(second.Name, secondMissed, attempts),
        };
        foreach (var (alive, expected) in new (string[], OutboundConfig)[]
        {
            ([], chosen == first.Name ? first : second),
            ([second.Name], second),
            ([first.Name, second.Name], first),
        })
        {
            var plan = Plan([Rule(balancer.Name)], [first, second], [balancer],
                alive: alive.ToHashSet(), paths: paths);
            Assert.Equal([expected.Mark], Assert.Single(plan.Legs).Exit.Marks);
            Assert.Equal(expected.Name, DnsRouting.Select(plan, "example.test").Way.Outbound);
        }
    }

    [Fact]
    public void TheDegradedFallbackDoesNotSendThroughAnUnreachableLocalMember()
    {
        var tunnel = First with { Kind = OutboundKind.Wg };
        var direct = LocalOutboundDefaults.Direct() with { Name = Second.Name, Mark = Second.Mark };
        var balancer = new Balancer { Name = "mix", Members = [direct.Name, tunnel.Name] };
        var paths = new Dictionary<string, OutboundState>
        {
            [tunnel.Name] = Path(tunnel.Name, 12) with { IsAlive = false },
            [direct.Name] = Path(direct.Name, 3),
        };
        var plan = Plan([Rule(balancer.Name)], [tunnel, direct], [balancer],
            alive: new HashSet<string>(), paths: paths);

        Assert.Equal(tunnel.Mark, Assert.Single(plan.Legs).Mark);
        Assert.Equal(tunnel.Mark, DnsRouting.Select(plan, "example.test").Way.Mark);

        var local = Plan([Rule(balancer.Name)], [tunnel, direct], [balancer],
            alive: new HashSet<string> { direct.Name }, paths: paths);
        Assert.Equal(direct.Mark, Assert.Single(local.Legs).Mark);
        Assert.Equal(direct.Mark, DnsRouting.Select(local, "example.test").Way.Mark);
    }

    private static OutboundState Path(string name, int missed, int attempts = 12) =>
        new(name, true, 0, 0, true, "",
            new ProbeReading(false, 2, DateTimeOffset.UnixEpoch) { Attempts = attempts, Missed = missed });

    [Fact]
    public async Task TheResolverSeparatesCachedAnswersWhenTheRouteOrRuleServersChange()
    {
        var plan = Plan([Rule()]);
        var calls = new List<(string Server, uint Mark)>();
        using var routes = new DnsRoutes(() => plan, (servers, mark) => new Book(servers[0], () => calls.Add((servers[0], mark))));
        var fallback = new Book("192.0.2.1");
        var resolver = new DnsResolver(fallback, new DnsCache(16), new DnsSets(new Ledger()), () => plan,
            Settings, new DnsState(), _ => Task.CompletedTask, routes: routes);
        var question = DnsBuilder.Question(1, "example.test");

        Assert.Equal("9.9.9.9", Address(await resolver.AnswerAsync(question, false, CancellationToken.None).ConfigureAwait(false)));
        await resolver.AnswerAsync(question, false, CancellationToken.None).ConfigureAwait(false);
        Assert.Single(calls);
        plan = Plan([Rule("second")]);
        Assert.Equal("8.8.8.8", Address(await resolver.AnswerAsync(question, false, CancellationToken.None).ConfigureAwait(false)));
        plan = Plan([WithRules(Rule("second"), Criterion(1, "4.4.4.4"))]);
        Assert.Equal("4.4.4.4", Address(await resolver.AnswerAsync(question, false, CancellationToken.None).ConfigureAwait(false)));
        Assert.Equal(3, calls.Count);
        Assert.Equal(0, fallback.Calls);
        plan = plan with { Ways = plan.Ways with { Alive = new HashSet<string>() } };
        Assert.Equal(DnsMessage.ServerFailure, DnsMessage.Read((await resolver.AnswerAsync(question, false, CancellationToken.None).ConfigureAwait(false))!)!.Code);
        Assert.Equal(3, calls.Count);
    }

    [Fact]
    public async Task TheResolverScopesStandInsByTheEffectiveDnsPolicy()
    {
        var plan = Plan([Rule()]);
        var standIns = new DnsStandIns();
        using var routes = new DnsRoutes(() => plan, (servers, _) => new Book(servers[0]));
        var names = new DomainMatcher([new GeoDomain(GeoDomainKind.Domain, "example.test")]);
        var resolver = new DnsResolver(new Book("192.0.2.1"), new DnsCache(16), new DnsSets(new Ledger()), () => plan,
            Settings, new DnsState(), _ => Task.CompletedTask, standIns: standIns, standing: _ => names, routes: routes);
        var question = DnsBuilder.Question(1, "example.test");
        var first = IPAddress.Parse(Address(await resolver.AnswerAsync(question, false, IPAddress.Parse("10.8.0.2"), CancellationToken.None).ConfigureAwait(false)));
        plan = Plan([Rule("second")]);
        var second = IPAddress.Parse(Address(await resolver.AnswerAsync(question, false, IPAddress.Parse("10.8.0.3"), CancellationToken.None).ConfigureAwait(false)));

        Assert.NotEqual(first, second);
        Assert.Equal("9.9.9.9", standIns.Real(first)!.ToString());
        Assert.Equal("8.8.8.8", standIns.Real(second)!.ToString());
    }

    [Fact]
    public async Task WarmingUsesThePolicyOfEachEntry()
    {
        var plan = Plan([Rule(), Rule("second", 2)]);
        var calls = new List<string>();
        using var routes = new DnsRoutes(() => plan, (servers, _) => new Book(servers[0], () => calls.Add(servers[0])));
        var fallback = new Book("192.0.2.1");

        await DnsWarm.AskAsync(fallback, [new DnsWarmName(1, "example.test"), new DnsWarmName(2, "example.test")],
            CancellationToken.None, routes.ForRule).ConfigureAwait(false);

        Assert.Contains("9.9.9.9", calls);
        Assert.Contains("8.8.8.8", calls);
        Assert.Equal(0, fallback.Calls);
        Assert.Null(await routes.ForRule(new DnsWarmName(999, "example.test"))
            .AskAsync(DnsBuilder.Question(1, "example.test"), false, CancellationToken.None).ConfigureAwait(false));
    }

    [Fact]
    public async Task BusyPoolsRemainAliveDuringEvictionAndDisposal()
    {
        var books = new List<WaitingBook>();
        var routes = new DnsRoutes(() => null, (_, _) =>
        {
            var book = new WaitingBook();
            books.Add(book);

            return book;
        });
        var question = DnsBuilder.Question(1, "example.test");
        var pending = Enumerable.Range(1, DnsRoutes.MaxPools).Select(index => routes.AskAsync(
            new DnsResolution(["1.1.1.1"], new DnsWay((uint)index, index.ToString(), null)), question, false, CancellationToken.None)).ToArray();

        Assert.Null(await routes.AskAsync(new DnsResolution(["8.8.8.8"], DnsWay.Host), question, false, CancellationToken.None).ConfigureAwait(false));
        routes.Dispose();
        Assert.All(books, book => Assert.False(book.Disposed));
        foreach (var book in books)
        {
            book.Answer.SetResult(null);
        }

        await Task.WhenAll(pending).ConfigureAwait(false);
        Assert.All(books, book => Assert.True(book.Disposed));
    }

    [Fact]
    public async Task InheritedDnsFailuresNameTheActualServerAndClearOnlyOnItsSuccess()
    {
        var link = First with { Id = 42, ParentId = 9, Kind = OutboundKind.Wg, Dns = ["10.8.0.1"] };
        var balancer = new Balancer { Id = 23, Name = "mix", Members = [link.Name] };
        var criterion = Criterion(1, "") with { DnsMode = TrafficDnsMode.Default, Dns = [] };
        var plan = Plan([WithRules(Rule("mix"), criterion), Rule("second", 2)], [link, Second], [balancer]);
        var works = false;
        using var routes = new DnsRoutes(() => plan, (servers, mark) =>
            new ProbeBook(() => mark != link.Mark || works ? servers[0] : null));
        var packet = DnsBuilder.Question(1, "example.test");

        Assert.Null(await routes.AskAsync(packet, false, CancellationToken.None).ConfigureAwait(false));
        var before = Assert.Single(routes.Failures);
        Assert.Equal(new DnsFailureSource("outbound", link.Id, link.Name), before.Source);
        Assert.Equal(link.Name, before.Outbound);
        Assert.Equal(["10.8.0.1:53"], before.Servers);
        Assert.Equal("warning", before.Severity);

        await routes.ForRule(new DnsWarmName(2, "example.test")).AskAsync(packet, false, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(before, Assert.Single(routes.Failures));
        works = true;
        await routes.AskAsync(packet, false, CancellationToken.None).ConfigureAwait(false);
        Assert.Empty(routes.Failures);
    }

    [Theory]
    [InlineData("balancer", 23L, "mix")]
    [InlineData("entry", 1L, "entry-1")]
    [InlineData("rule", 64L, "rule-64")]
    [InlineData("system", null, "")]
    public async Task RouteFailureNamesWhereTheDnsIsConfigured(string kind, long? id, string name)
    {
        var action = kind == "system" ? RouteAction.Direct : RouteAction.Out;
        var criterion = kind is "balancer" or "system"
            ? Criterion(64, "") with { DnsMode = TrafficDnsMode.Default, Dns = [] }
            : Criterion(64, "9.9.9.9");
        var entry = Rule("mix") with { Action = action };
        var rules = kind == "rule" ? new[] { criterion, Criterion(65, "1.1.1.1") } : new[] { criterion };
        var balancer = new Balancer { Id = 23, Name = "mix", Members = [First.Name], Dns = ["10.8.0.1"] };
        var plan = Plan([WithRules(entry, rules)], balancers: [balancer]) with { HostDns = ["127.0.0.53"] };
        using var routes = new DnsRoutes(() => plan, (_, _) => new ProbeBook(() => null));

        await routes.AskAsync(DnsBuilder.Question(1, "example.test"), false, CancellationToken.None).ConfigureAwait(false);

        Assert.Equal(new DnsFailureSource(kind, id, name), Assert.Single(routes.Failures).Source);
    }

    [Fact]
    public async Task CloseChecksLogOneWarningAndSpacedFailuresEscalate()
    {
        var plan = Plan([Rule()]);
        var time = new Clock(DateTimeOffset.UnixEpoch);
        var journal = new List<DnsRouteFailure>();
        var report = new DnsFailureReport(() => plan, time, failure =>
        {
            journal.Add(failure);
            return true;
        });
        var answering = false;
        using var routes = new DnsRoutes(() => plan, (_, _) => new ProbeBook(() => answering ? "9.9.9.9" : null), failures: report);
        var packet = DnsBuilder.Question(1, "example.test");

        for (var attempt = 0; attempt < 4; attempt++)
        {
            await routes.AskAsync(packet, false, CancellationToken.None).ConfigureAwait(false);
        }

        Assert.Equal("warning", Assert.Single(routes.Failures).Severity);
        Assert.NotNull(Assert.Single(journal).JournalReference);
        time.Pass(TimeSpan.FromSeconds(2));
        await routes.AskAsync(packet, false, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal("warning", Assert.Single(routes.Failures).Severity);
        time.Pass(TimeSpan.FromSeconds(2));
        await routes.AskAsync(packet, false, CancellationToken.None).ConfigureAwait(false);

        Assert.Equal("error", Assert.Single(routes.Failures).Severity);
        Assert.Equal(2, journal.Count);
        answering = true;
        await routes.AskAsync(packet, false, CancellationToken.None).ConfigureAwait(false);
        Assert.Empty(routes.Failures);
        Assert.Equal(2, journal.Count);
    }

    [Fact]
    public void FilteredWarningsHaveNoJournalLinkAndCanBeRecordedAfterALevelChange()
    {
        var plan = Plan([Rule()]);
        var enabled = false;
        var report = new DnsFailureReport(() => plan, record: _ => enabled);
        var path = DnsRouting.Select(plan, "example.test").Path;
        report.Write(path, report.Begin(), "timed out");
        Assert.Null(Assert.Single(report.Read()).JournalReference);

        enabled = true;
        report.Write(path, report.Begin(), "timed out");
        Assert.NotNull(Assert.Single(report.Read()).JournalReference);
    }

    [Fact]
    public void ReappearanceUsesTheExactJournalEventForTheCurrentReasonAndSeverity()
    {
        var plan = Plan([Rule()]);
        var time = new Clock(DateTimeOffset.UnixEpoch);
        var journal = new List<DnsRouteFailure>();
        var report = new DnsFailureReport(() => plan, time, failure =>
        {
            journal.Add(failure);
            return true;
        });
        var path = DnsRouting.Select(plan, "example.test").Path;

        report.Write(path, report.Begin(), "timed out");
        var first = Assert.Single(report.Read());
        Assert.NotNull(first.JournalReference);
        report.Write(path, report.Begin(), null);
        Assert.Empty(report.Read());
        report.Write(path, report.Begin(), "timed out");
        Assert.Equal(first.JournalReference, Assert.Single(report.Read()).JournalReference);
        Assert.Single(journal);

        report.Write(path, report.Begin(), "network is unreachable");
        var changed = Assert.Single(report.Read());
        Assert.NotEqual(first.JournalReference, changed.JournalReference);
        Assert.Equal(changed, journal[^1]);
        report.Write(path, report.Begin(), "network is unreachable", persistent: true);
        var error = Assert.Single(report.Read());
        Assert.NotEqual(changed.JournalReference, error.JournalReference);
        Assert.Equal("error", error.Severity);
        Assert.Equal(error, journal[^1]);
    }

    [Theory]
    [InlineData("outbound", "linked server 'bor'", "Routing > Linked servers > 'bor' > Server DNS")]
    [InlineData("balancer", "balancer 'bor'", "Routing > Balancers > 'bor' > Balancer DNS")]
    [InlineData("entry", "routing rule 'bor'", "Routing > 'bor' > DNS for domains")]
    [InlineData("rule", "address set 'bor'", "Routing > Addresses > 'bor' > DNS addresses")]
    [InlineData("system", "the system DNS of this server", "System DNS settings on this server")]
    public void JournalNamesTheCauseAndWhereToEditTheEffectiveDns(string kind, string source, string setting)
    {
        var failure = new DnsRouteFailure("key", new DnsFailureSource(kind, 1, "bor"), "remote",
            ["10.8.0.1:53"], "timed out", "warning", Guid.NewGuid());

        var message = DnsHost.FailureMessage(failure);

        Assert.Contains($"DNS failed for {source} via 'remote'.", message, StringComparison.Ordinal);
        Assert.Contains("Timed out.", message, StringComparison.Ordinal);
        Assert.Contains($"Check {setting}.", message, StringComparison.Ordinal);
        Assert.Contains("10.8.0.1:53", message, StringComparison.Ordinal);
    }

    [Fact]
    public void JournalNamesTheConnectionSettingWhenThePathBreaksBeforeDns()
    {
        var failure = new DnsRouteFailure("key", new DnsFailureSource("outbound", 1, "bor"), "bor",
            [], "the linked server carries no traffic", "error", Guid.NewGuid()) { Code = "outbound-down" };

        Assert.Equal("DNS failed for linked server 'bor'. The linked server carries no traffic. Check Routing > Linked servers > 'bor' > Connections.",
            DnsHost.FailureMessage(failure));
    }

    [Fact]
    public async Task ExplicitCheckNeedsBothQueriesToFailBeforeEscalating()
    {
        var plan = Plan([Rule()]);
        var answers = new Queue<string?>([null, "9.9.9.9", null, null]);
        using var routes = new DnsRoutes(() => plan, (_, _) => new ProbeBook(answers.Dequeue));

        await routes.CheckClientAsync("example.test", null, null, CancellationToken.None).ConfigureAwait(false);
        Assert.Empty(routes.Failures);

        await routes.CheckClientAsync("example.test", null, null, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal("error", Assert.Single(routes.Failures).Severity);
    }

    [Fact]
    public async Task AppliesChangedDnsOnceThroughTheConfiguredPathAndUsesASyntheticName()
    {
        var criterion = Criterion(3, "9.9.9.9") with { Targets = ["internal.example.test"] };
        var addresses = Criterion(4, "1.1.1.1") with { Targets = ["192.0.2.0/24"] };
        var entry = WithRules(Rule(), criterion, addresses);
        var plan = Plan([entry]);
        var asked = new List<(string Server, uint Mark, string Name)>();
        var recovered = false;
        using var routes = new DnsRoutes(() => plan, (servers, mark) =>
            new ProbeBook(() => recovered || servers[0] == "9.9.9.9" ? "192.0.2.1" : null,
                name => asked.Add((servers[0], mark, name))));

        await routes.CheckAppliedAsync(plan, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(2, asked.Count);
        Assert.All(asked, one => Assert.Equal(("9.9.9.9", First.Mark, "example.com"), one));
        Assert.Empty(routes.Failures);
        plan = Plan([entry]);
        await routes.CheckAppliedAsync(plan, CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(2, asked.Count);

        plan = Plan([WithRules(entry, criterion with { Dns = ["8.8.8.8"] }, addresses)]);
        await routes.CheckAppliedAsync(plan, CancellationToken.None).ConfigureAwait(false);

        Assert.Equal(4, asked.Count);
        Assert.Equal(("8.8.8.8", First.Mark, "example.com"), asked[^1]);
        var failure = Assert.Single(routes.Failures);
        Assert.Equal(["8.8.8.8:53"], failure.Servers);
        Assert.Equal("error", failure.Severity);

        recovered = true;
        await routes.CheckAppliedAsync(plan, CancellationToken.None, retryFailures: true).ConfigureAwait(false);
        Assert.Equal(6, asked.Count);
        Assert.Empty(routes.Failures);
        await routes.CheckAppliedAsync(plan, CancellationToken.None, retryFailures: true).ConfigureAwait(false);
        Assert.Equal(6, asked.Count);
        await routes.CheckAppliedAsync(plan, CancellationToken.None, force: true).ConfigureAwait(false);
        Assert.Equal(8, asked.Count);
    }

    [Fact]
    public async Task ASlowFailureDoesNotOutliveANewerSuccess()
    {
        var plan = Plan([Rule()]);
        var old = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = 0;
        var packet = DnsBuilder.Question(1, "example.test");
        using var routes = new DnsRoutes(() => plan, (_, _) =>
            new DeferredBook(() => ++call == 1 ? old.Task : Task.FromResult<byte[]?>(packet)));

        var waiting = routes.AskAsync(packet, false, CancellationToken.None);
        await routes.AskAsync(packet, false, CancellationToken.None).ConfigureAwait(false);
        old.SetResult(null);
        await waiting.ConfigureAwait(false);

        Assert.Empty(routes.Failures);
    }

    [Fact]
    public async Task NewSettingsDiscardAnOldInFlightFailure()
    {
        var plan = Plan([Rule()]);
        var waiter = new WaitingBook();
        using var routes = new DnsRoutes(() => plan, (servers, _) => servers[0] == "9.9.9.9" ? waiter : new ProbeBook(() => null));
        var packet = DnsBuilder.Question(1, "example.test");
        var old = routes.AskAsync(packet, false, CancellationToken.None);
        plan = Plan([WithRules(Rule(), Criterion(1, "4.4.4.4"))]);

        await routes.AskAsync(packet, false, CancellationToken.None).ConfigureAwait(false);
        waiter.Answer.SetResult(null);
        await old.ConfigureAwait(false);

        Assert.Equal(["4.4.4.4:53"], Assert.Single(routes.Failures).Servers);
        plan = Plan([Rule() with { Action = RouteAction.Block }]);
        await routes.AskAsync(packet, false, CancellationToken.None).ConfigureAwait(false);
        Assert.Empty(routes.Failures);
    }

    [Fact]
    public void MissingDnsLeavesARoutingFailureWithoutMakingTheListenerFail()
    {
        var plan = Plan([WithRules(Rule("first"), Criterion(1, "") with { Dns = [] })]);
        var report = new DnsFailureReport(() => plan);
        using var routes = new DnsRoutes(() => plan, failures: report);
        var state = new DnsState();
        state.Observe(report);
        state.Started(["10.8.0.1"], DateTimeOffset.UnixEpoch);
        var dns = new DnsSets(new Ledger());

        Assert.Equal("no-rule-dns", routes.Select("example.test").Way.Fault?.Code);
        var body = DnsAnswers.Resolver(Settings, state, dns, plan).State;

        Assert.True(body.IsRunning);
        Assert.Empty(body.Fault);
        var failure = Assert.Single(body.DnsFailures);
        Assert.Equal("error", failure.Severity);
        var response = JsonSerializer.SerializeToElement(failure, JsonSerializerOptions.Web);
        Assert.Equal("no-rule-dns", response.GetProperty("code").GetString());
        state.Stopped("port is taken");
        var stopped = DnsAnswers.Resolver(Settings, state, dns, plan).State;
        Assert.Equal("port is taken", stopped.Fault);
        Assert.Equal(body.DnsFailures, stopped.DnsFailures);
    }

    private static string Address(byte[]? answer) => DnsMessage.Read(answer!)!.Addresses.Single().ToString();

    private static TrafficRule Criterion(long id, string server) => new()
    {
        Id = id,
        Name = "rule-" + id,
        Targets = ["example.test"],
        Dns = [server],
    };

    private static RouteRule Rule(string outbound = "first", long id = 1) => WithRules(new RouteRule
    {
        Id = id,
        Name = "entry-" + id,
        Position = (int)id,
        Outbound = outbound,
    }, Criterion(id, outbound == "second" ? "8.8.8.8" : "9.9.9.9"));

    private static RouteRule WithRules(RouteRule entry, params TrafficRule[] rules) => entry with
    {
        RuleIds = [.. rules.Select(rule => rule.Id)],
        Criteria = rules,
    };

    private static RoutePlan Plan(IReadOnlyList<RouteRule> rules, IReadOnlyList<OutboundConfig>? outbounds = null,
        IReadOnlyList<Balancer>? balancers = null, IReadOnlyList<TunnelClient>? clients = null, IReadOnlySet<string>? alive = null,
        IReadOnlyDictionary<string, OutboundState>? paths = null) =>
        RoutePlan.Build(rules, outbounds ?? [First, Second], GeoIndex.Load([], new MemoryGeoFiles()), ["awg1", "awg2"],
            Settings, balancers, alive, clients, paths: paths);

    private sealed class Book(string address, Action? called = null) : IDnsUpstream
    {
        public int Calls { get; private set; }

        public Task<byte[]?> AskAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct)
        {
            Calls++;
            called?.Invoke();
            var asked = DnsMessage.Read(question.Span)!;
            var answers = asked.Type == DnsRecordType.A
                ? new[] { new Told(asked.Question, asked.Type, 300, address) }
                : [];

            return Task.FromResult<byte[]?>(DnsBuilder.Answer(asked.Id, asked.Question, asked.Type, answers));
        }
    }

    private sealed class DeferredBook(Func<Task<byte[]?>> answer) : IDnsUpstream
    {
        public Task<byte[]?> AskAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct) => answer();
    }

    private sealed class ProbeBook(Func<string?> answer, Action<string>? asked = null) : IDnsUpstream
    {
        public Task<byte[]?> AskAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct)
        {
            asked?.Invoke(DnsMessage.Read(question.Span)!.Question);

            return answer() is { } address
                ? new Book(address).AskAsync(question, stream, ct)
                : Task.FromResult<byte[]?>(null);
        }
    }

    private sealed class WaitingBook : IDnsUpstream, IDisposable
    {
        public TaskCompletionSource<byte[]?> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Disposed { get; private set; }

        public Task<byte[]?> AskAsync(ReadOnlyMemory<byte> question, bool stream, CancellationToken ct) => Answer.Task;

        public void Dispose() => Disposed = true;
    }
}
