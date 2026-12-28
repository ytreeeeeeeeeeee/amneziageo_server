using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Subscriptions;
using AmneziaGeo.Server.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace AmneziaGeo.Server.Tests;

[Collection(PanelCommandTests.Utility)]
public sealed class FederationPolicyCommandTests : IDisposable
{
    private const string Address = "https://peer.example.net/";
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("amneziageo-standalone-policy-");

    [Fact]
    public async Task UpdatesProviderAllowsOnlyOutgoingSettings()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateSlimBuilder([]);
        await builder.AddStandaloneUpdateFederationAsync(new ReleaseStore(_folder.FullName), ct).ConfigureAwait(false);
        var app = builder.Build();
        await using (app.ConfigureAwait(false))
        {
            var peer = Guid.NewGuid();
            var link = new FederationCredentials("test-link", [1]);
            await AddPeerAsync(app, peer, "updates", "send", link, ct).ConfigureAwait(false);
            await AssertCommandOutputAsync(app, peer, ct).ConfigureAwait(false);
            Assert.Equal(0, await RunPolicyAsync(app, peer, ct, "--manual").ConfigureAwait(false));
            var publish = await RunPolicyAsync(app, peer, ct, "updates", "publish-to-clients", "on").ConfigureAwait(false);
            Assert.Equal(0, publish);
            var pause = await RunPolicyAsync(app, peer, ct, "updates", "send-catalog", "off").ConfigureAwait(false);
            Assert.Equal(0, pause);
            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, "updates", "receive-catalog", "on").ConfigureAwait(false));
            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, "updates", "trusted", "on").ConfigureAwait(false));
            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, "configs", "trusted", "on").ConfigureAwait(false));
            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, "--manual", "--auto").ConfigureAwait(false));
            Assert.Equal(2, (await CaptureCommandAsync(app, peer, "grant-public", "unused", ct).ConfigureAwait(false)).ExitCode);

            var policy = await ReadPolicyAsync(app, peer, ct).ConfigureAwait(false);
            Assert.False(policy.AutomaticRefresh);
            var role = Assert.Single(policy.Roles);
            Assert.Equal("updates", role.Role);
            Assert.False(role.SendCatalog);
            Assert.True(role.PublishToClients);
            Assert.False(role.ReceiveCatalog);
            Assert.False(role.Own);
            Assert.Equal(0, await RunPolicyAsync(app, peer, ct, "--auto").ConfigureAwait(false));
            Assert.False((await ReadPolicyAsync(app, peer, ct).ConfigureAwait(false)).AutomaticRefresh);
            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, "updates", "receive", "on").ConfigureAwait(false));
            var resume = await RunPolicyAsync(app, peer, ct, "updates", "send", "on").ConfigureAwait(false);
            Assert.Equal(0, resume);
            var resumed = await ReadPolicyAsync(app, peer, ct).ConfigureAwait(false);
            var active = Assert.Single(resumed.Roles);
            Assert.True(active.SendCatalog);
            Assert.True(active.PublishToClients);
        }
    }

    [Fact]
    public async Task RetiredConfigurationHostCannotNegotiateAccess()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateSlimBuilder([]);
        builder.AddStandaloneFederation(_folder.FullName, "configs", new SubscriptionSettings { IsEnabled = true },
            new SubscriptionPublications(_folder.FullName));
        var app = builder.Build();
        await using (app.ConfigureAwait(false))
        {
            await app.PrepareStandaloneFederationAsync(ct).ConfigureAwait(false);
            app.MapStandaloneFederation();
            Assert.Equal(2, await StandaloneFederationCommands.RunAsync(app,
                ["federation", "invite", "https://legacy.example.test/", "both"], ct).ConfigureAwait(false));
            Assert.Empty(((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources);
        }
    }

    [Fact]
    public async Task PublicationCommandsRequireOwnershipAndFollowThePairedDirection()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateSlimBuilder([]);
        const string role = "subscriptions";
        var publications = new SubscriptionPublications(_folder.FullName);
        builder.AddStandaloneFederation(_folder.FullName, role, new SubscriptionSettings(), publications);
        var app = builder.Build();
        await using (app.ConfigureAwait(false))
        {
            await app.PrepareStandaloneFederationAsync(ct).ConfigureAwait(false);
            var peer = Guid.NewGuid();
            var link = new FederationCredentials("test-link", [1]);
            const string publication = "publication";
            await AddPeerAsync(app, peer, role, "both", link, ct).ConfigureAwait(false);

            var grants = app.Services.GetRequiredService<StandaloneFederationGrants>();
            Assert.Null(await grants.MintAsync(peer, link.LinkId, publication, ct).ConfigureAwait(false));
            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, role, "trusted", "on").ConfigureAwait(false));
            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, role, "allow-recovery", "on").ConfigureAwait(false));
            Assert.Equal(0, await RunPolicyAsync(app, peer, ct, role, "own", "on").ConfigureAwait(false));
            var token = await grants.MintAsync(peer, link.LinkId, publication, ct).ConfigureAwait(false);
            Assert.NotNull(token);
            Assert.Equal(0, await RunPolicyAsync(app, peer, ct, role, "own", "off").ConfigureAwait(false));
            Assert.Empty(await grants.ReadAsync(peer, link.LinkId, ct).ConfigureAwait(false));
            Assert.Null(await grants.MintAsync(peer, link.LinkId, publication, ct).ConfigureAwait(false));
            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, role, "trusted", "on").ConfigureAwait(false));
            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, role, "allow-recovery", "on").ConfigureAwait(false));
            Assert.Equal(0, await RunPolicyAsync(app, peer, ct, role, "own", "on").ConfigureAwait(false));
            Assert.Empty(await grants.ReadAsync(peer, link.LinkId, ct).ConfigureAwait(false));
            var newToken = await grants.MintAsync(peer, link.LinkId, publication, ct).ConfigureAwait(false);
            Assert.NotNull(newToken);
            Assert.NotEqual(token, newToken);

            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, "--manual").ConfigureAwait(false));
            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, role, "receive-catalog", "off").ConfigureAwait(false));
            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, role, "receive-replicas", "off").ConfigureAwait(false));
            Assert.Equal(2, await RunPolicyAsync(app, peer, ct, role, "serve-replicas", "off").ConfigureAwait(false));
            var state = await ReadPolicyAsync(app, peer, ct).ConfigureAwait(false);
            Assert.True(state.AutomaticRefresh);
            var settings = Assert.Single(state.Roles);
            Assert.True(settings.ReceiveCatalog);
            Assert.True(settings.ReceiveReplicas);
            Assert.True(settings.ServeReplicas);
            Assert.Equal(0, await RunPolicyAsync(app, peer, ct, role, "receive-replicas", "on").ConfigureAwait(false));
            Assert.Equal(0, await RunPolicyAsync(app, peer, ct, role, "serve-replicas", "on").ConfigureAwait(false));
            Assert.Equal(state.Revision, (await ReadPolicyAsync(app, peer, ct).ConfigureAwait(false)).Revision);
        }
    }

    [Fact]
    public async Task PublicPublicationGrantsKeepTheirOwnTokensAndNeverExportOriginals()
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateSlimBuilder([]);
        const string role = "subscriptions";
        var publications = new SubscriptionPublications(_folder.FullName);
        builder.AddStandaloneFederation(_folder.FullName, role, new SubscriptionSettings(), publications);
        var app = builder.Build();
        await using (app.ConfigureAwait(false))
        {
            await app.PrepareStandaloneFederationAsync(ct).ConfigureAwait(false);
            var peer = Guid.NewGuid();
            var receiver = Guid.NewGuid();
            var link = new FederationCredentials("test-link", [1]);
            await AddPeerAsync(app, peer, role, "both", link, ct).ConfigureAwait(false);
            await AddPeerAsync(app, receiver, role, "receive", link, ct).ConfigureAwait(false);
            var endpoint = new ServerConfig
            {
                Id = 1, Name = "synthetic-interface", Host = "origin.example.test",
                ListenPort = 51820, PublicKey = Curve25519.Create().PublicKey,
            };
            var first = ClientDefaults.Fresh(endpoint.Id, "first") with { Id = 11, Address = ["10.0.0.2/32"] };
            var next = ClientDefaults.Fresh(endpoint.Id, "next") with { Id = 12, Address = ["10.0.0.3/32"] };
            var publication = new SubscriptionPublication
            {
                Id = "synthetic-publication", Version = 1,
                Configs = [Sheet(endpoint, next), Sheet(endpoint, first)],
            };
            Assert.True(await publications.PublishAsync(publication, ct).ConfigureAwait(false));
            var idFile = Path.Combine(_folder.FullName, "publication-id");
            await File.WriteAllTextAsync(idFile, publication.Id, ct).ConfigureAwait(false);

            var grants = app.Services.GetRequiredService<StandaloneFederationGrants>();
            var (receive, _) = await CaptureCommandAsync(app, receiver, "grant-public", idFile, ct).ConfigureAwait(false);
            Assert.Equal(2, receive);
            Assert.Null(await grants.MintAsync(receiver, link.LinkId, publication.Id, ct, publicOnly: true).ConfigureAwait(false));
            var (untrusted, _) = await CaptureCommandAsync(app, peer, "grant", idFile, ct).ConfigureAwait(false);
            Assert.Equal(2, untrusted);
            var (publicResult, publicOutput) = await CaptureCommandAsync(app, peer, "grant-public", idFile, ct).ConfigureAwait(false);
            Assert.Equal(0, publicResult);
            var publicUrl = new Uri(publicOutput.Trim());
            Assert.StartsWith($"/api/federation/public/{role}/", publicUrl.AbsolutePath);
            var tokenHash = Base64Url.EncodeToString(RefreshTokenStore.Fingerprint(publicUrl.Segments[^1]));

            var issued = Assert.Single(await grants.ReadAsync(peer, link.LinkId, ct, publicOnly: true).ConfigureAwait(false));
            Assert.Equal(tokenHash, issued.TokenHash);
            Assert.Empty(await grants.ReadAsync(peer, link.LinkId, ct).ConfigureAwait(false));
            var (duplicate, _) = await CaptureCommandAsync(app, peer, "grant-public", idFile, ct).ConfigureAwait(false);
            Assert.Equal(2, duplicate);

            var source = app.Services.GetRequiredService<IFederationReplicaSource>();
            var state = await ReadStateAsync(app, peer, ct).ConfigureAwait(false);
            Assert.Empty(await source.BuildAsync(state, FederationReplicaSync.ExpandedVersion, ct).ConfigureAwait(false));
            var view = Assert.Single(await source.BuildAsync(state, FederationReplicaSync.PublicVersion, ct).ConfigureAwait(false));
            Assert.Equal(tokenHash, view.TokenHash);
            Assert.Null(view.Body);
            Assert.Equal(role, view.DeliveryRole);
            Assert.Equal(new[] { next.Id, first.Id }, view.PublicProfiles!.Select(profile => profile.MemberId));
            Assert.Equal(new[] { next.PublicKey, first.PublicKey }, view.PublicProfiles!.Select(profile => profile.ClientPublicKey));
            var serialized = JsonSerializer.Serialize(view, FederationProtocol.Json);
            Assert.DoesNotContain(first.PrivateKey, serialized);
            Assert.DoesNotContain(next.PrivateKey, serialized);
            Assert.DoesNotContain(publication.Id, serialized);
            Assert.DoesNotContain("irrelevant-text", serialized);

            Assert.Equal(0, await RunPolicyAsync(app, peer, ct, role, "own", "on").ConfigureAwait(false));
            var (fullResult, fullOutput) = await CaptureCommandAsync(app, peer, "grant", idFile, ct).ConfigureAwait(false);
            Assert.Equal(0, fullResult);
            Assert.DoesNotContain("/public/", fullOutput);
            state = await ReadStateAsync(app, peer, ct).ConfigureAwait(false);
            Assert.Empty(await source.BuildAsync(state, FederationReplicaSync.ExpandedVersion, ct).ConfigureAwait(false));
            var newWire = await source.BuildAsync(state, FederationReplicaSync.PublicVersion, ct).ConfigureAwait(false);
            Assert.Equal(2, newWire.Length);
            for (var index = 2; index < FederationStore.MaxReplicaGrants; index++)
            {
                Assert.NotNull(await grants.MintAsync(peer, link.LinkId, $"additional-{index}", ct, publicOnly: true)
                    .ConfigureAwait(false));
            }

            Assert.Null(await grants.MintAsync(peer, link.LinkId, "over-limit", ct).ConfigureAwait(false));
            Assert.Null(await grants.MintAsync(peer, link.LinkId, "over-limit", ct, publicOnly: true).ConfigureAwait(false));
            Assert.Equal(0, await RunPolicyAsync(app, peer, ct, role, "own", "off").ConfigureAwait(false));
            state = await ReadStateAsync(app, peer, ct).ConfigureAwait(false);
            Assert.Empty(await grants.ReadAsync(peer, link.LinkId, ct).ConfigureAwait(false));
            var kept = Assert.Single(await source.BuildAsync(state, FederationReplicaSync.PublicVersion, ct).ConfigureAwait(false));
            Assert.Equal(tokenHash, kept.TokenHash);
            Assert.Null(kept.Body);
            var (revoked, _) = await CaptureCommandAsync(app, peer, "revoke-public", idFile, ct).ConfigureAwait(false);
            Assert.Equal(0, revoked);
            Assert.Empty(await source.BuildAsync(state, FederationReplicaSync.PublicVersion, ct).ConfigureAwait(false));
        }
    }

    private static ClientSheet Sheet(ServerConfig endpoint, TunnelClient client) => new(
        "irrelevant-text", endpoint.Name, "irrelevant-text", "irrelevant-text.conf", "irrelevant-text",
        ClientLink.Link(endpoint, client), client.Id);

    private static async Task<(int ExitCode, string Output)> CaptureCommandAsync(
        WebApplication app, Guid peer, string command, string file, CancellationToken ct)
    {
        var before = Console.Out;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        Console.SetOut(output);
        try
        {
            var code = await StandaloneFederationCommands.RunAsync(app, ["federation", command, peer.ToString(), file], ct)
                .ConfigureAwait(false);
            return (code, output.ToString());
        }
        finally
        {
            Console.SetOut(before);
        }
    }

    private static async Task AssertCommandOutputAsync(WebApplication app, Guid peer, CancellationToken ct)
    {
        var before = Console.Out;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        Console.SetOut(output);
        try
        {
            Assert.Equal(0, await RunPolicyAsync(app, peer, ct).ConfigureAwait(false));
        }
        finally
        {
            Console.SetOut(before);
        }

        using var document = JsonDocument.Parse(output.ToString());
        var data = document.RootElement;
        Assert.Equal(peer, data.GetProperty("serverId").GetGuid());
        Assert.True(data.GetProperty("exchange").GetProperty("enabled").GetBoolean());
        Assert.False(data.GetProperty("policy").GetProperty("automaticRefresh").GetBoolean());
        Assert.False(data.TryGetProperty("peerKey", out _));
        Assert.False(data.TryGetProperty("linkId", out _));
    }

    private static Task<int> RunPolicyAsync(WebApplication app, Guid peer, CancellationToken ct, params string[] changes) =>
        StandaloneFederationCommands.RunAsync(app, ["federation", "policy", peer.ToString(), .. changes], ct);

    private static async Task AddPeerAsync(WebApplication app, Guid peer, string role, string direction,
        FederationCredentials link, CancellationToken ct)
    {
        var scope = app.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var store = scope.ServiceProvider.GetRequiredService<FederationStore>();
            var roles = JsonSerializer.Serialize(new[] { new FederationRole(role, direction) }, FederationProtocol.Json);
            Assert.True(await store.AddPeerAsync(peer, Address, roles, DateTimeOffset.UtcNow, ct, link).ConfigureAwait(false));
        }
    }

    private static async Task<FederationPeerPolicy> ReadPolicyAsync(WebApplication app, Guid peer, CancellationToken ct) =>
        (await ReadStateAsync(app, peer, ct).ConfigureAwait(false)).Policy;

    private static async Task<FederationExchangeState> ReadStateAsync(WebApplication app, Guid peer, CancellationToken ct)
    {
        var scope = app.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var store = scope.ServiceProvider.GetRequiredService<FederationStore>();
            var state = await store.FindExchangeAsync(peer, ct).ConfigureAwait(false);
            Assert.NotNull(state);
            return state;
        }
    }

    public void Dispose()
    {
        var options = new StandaloneFederationOptions("updates", true, Path.Combine(_folder.FullName, "federation", "exchange.db"));
        using var connection = new SqliteConnection(options.ConnectionString);
        SqliteConnection.ClearPool(connection);
        _folder.Delete(recursive: true);
    }
}
