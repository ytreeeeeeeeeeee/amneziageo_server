using System.Net.Http.Json;
using System.Security.Cryptography;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Updates;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AmneziaGeo.Server.Tests;

public sealed partial class FederationNodesTests
{
    [Fact]
    public async Task UpdateTransferBindsTheDownloadToTheSignedOfferAndLivePermissions()
    {
        var ct = TestContext.Current.CancellationToken;
        using var provider = new Node("a", "updates");
        using var mirror = new Node("b", "updates");
        await ConnectAsync(provider, mirror, ct).ConfigureAwait(false);
        var invite = await provider.InviteAsync(new("updates", "send"), ct).ConfigureAwait(false);
        var paired = await mirror.Pairing.PairAsync(new(invite, mirror.Address, [new("updates", "receive")]), ct).ConfigureAwait(false);
        Assert.Equal(200, paired.Status);
        var directory = Directory.CreateTempSubdirectory("ag-update-transfer-");
        try
        {
            var releases = new ReleaseStore(directory.FullName) { LinkedOnly = true };
            var tag = new ReleaseTag(new Version(2, 0, 3, 0), ReleaseChannel.Stable, 0);
            var name = ReleaseSlots.Of(tag.Version).First().Name;
            var bytes = RandomNumberGenerator.GetBytes(128 * 1024 + 1);
            var folder = directory.CreateSubdirectory(Path.Combine(ReleaseStore.Folder, tag.ToString()));
            var file = Path.Combine(folder.FullName, name);
            await File.WriteAllBytesAsync(file, bytes, ct).ConfigureAwait(false);
            _ = releases.Read(tag.ToString());
            var item = Assert.Single(FederationUpdateCatalog.ReadReleases(releases, ct));
            var offered = new FederationCatalog("updates", true, [item], true, 8443, "feed") { LinkedOnly = true };
            var outgoing = FederationSync.ForExchange([offered]);
            var signed = Assert.Single(outgoing);
            Assert.False(signed.PublishToClients);
            Assert.Null(signed.ServicePort);
            Assert.Null(signed.ServicePath);
            var state = (await provider.Store.FindExchangeAsync(mirror.Id, ct).ConfigureAwait(false))!;
            var linkId = state.Credentials!.LinkId;
            var issuer = await provider.Store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
            var source = new StandaloneUpdateCatalog(releases, NullLogger<StandaloneUpdateCatalog>.Instance);
            var sender = Transfer(provider, provider);
            var channel = new UpdateTestChannel(sender);
            var receiver = Transfer(mirror, channel);
            Assert.False(await receiver.CanReceiveAsync(provider.Id, item, ct).ConfigureAwait(false));
            await AdvertiseAsync(signed).ConfigureAwait(false);
            Assert.False(await sender.CanReceiveAsync(mirror.Id, item, ct).ConfigureAwait(false));
            Assert.False(await receiver.CanReceiveAsync(provider.Id, item with { Bytes = 12 }, ct).ConfigureAwait(false));

            using var output = new MemoryStream();
            Assert.True(await receiver.DownloadAsync(provider.Id, item, output, ct).ConfigureAwait(false));
            Assert.Equal(bytes, output.ToArray());
            Assert.NotNull(channel.Envelope);
            Assert.Equal(403, (await channel.SendAsync(channel.Envelope, ct).ConfigureAwait(false)).Status);
            var signer = await mirror.Store.GetSigningIdentityAsync(ct).ConfigureAwait(false);
            var message = new FederationUpdateRequest(1, mirror.Id, provider.Id, linkId,
                DateTimeOffset.UtcNow, FederationSignatures.NewNonce(), item);
            foreach (var invalid in new[]
            {
                message with { RecipientId = mirror.Id },
                message with { LinkId = "other" },
                message with { SentAt = DateTimeOffset.UtcNow.AddHours(-1) },
                message with { Item = item with { Id = "v2.0.3.0:../private" } },
            })
            {
                var response = await channel.SendAsync(FederationSignatures.SignDocument(signer, invalid), ct).ConfigureAwait(false);
                Assert.Equal(403, response.Status);
            }

            var wrongKey = FederationSignatures.SignDocument(issuer, message) with { SenderId = mirror.Id };
            Assert.Equal(403, (await channel.SendAsync(wrongKey, ct).ConfigureAwait(false)).Status);
            var changed = message with { Item = item with { Sha256 = new string('b', 64) } };
            Assert.Equal(409, (await channel.SendAsync(FederationSignatures.SignDocument(signer, changed), ct).ConfigureAwait(false)).Status);

            provider.Installed = [];
            Assert.False(await receiver.DownloadAsync(provider.Id, item, Stream.Null, ct).ConfigureAwait(false));
            provider.Installed = ["updates"];
            Assert.True(await provider.UpdateAsync(policy => policy with { SendCatalog = false, PublishToClients = false }, ct)
                .ConfigureAwait(false));
            Assert.False(await receiver.DownloadAsync(provider.Id, item, Stream.Null, ct).ConfigureAwait(false));
            Assert.True(await provider.UpdateAsync(policy => policy with { SendCatalog = true }, ct).ConfigureAwait(false));

            mirror.Installed = [];
            Assert.False(await receiver.CanReceiveAsync(provider.Id, item, ct).ConfigureAwait(false));
            mirror.Installed = ["updates"];
            await AdvertiseAsync(signed with { PublishToClients = true, ServicePort = 8445, ServicePath = "updates" })
                .ConfigureAwait(false);
            channel.PublicFile = new Uri($"https://a.example.test:8445/updates/releases/{tag}/{name}");
            channel.Bytes = bytes;
            Assert.True(await receiver.DownloadAsync(provider.Id, item, Stream.Null, ct).ConfigureAwait(false));
            channel.Bytes = bytes[..^1];
            Assert.False(await receiver.DownloadAsync(provider.Id, item, Stream.Null, ct).ConfigureAwait(false));
            channel.Bytes = [.. bytes, 0];
            Assert.False(await receiver.DownloadAsync(provider.Id, item, Stream.Null, ct).ConfigureAwait(false));
            channel.Bytes = new byte[bytes.Length];
            Assert.False(await receiver.DownloadAsync(provider.Id, item, Stream.Null, ct).ConfigureAwait(false));
            channel.Bytes = bytes;
            channel.Revoke = () => mirror.Store.SetEnabledAsync(provider.Id, paired.Data!.PairedAt, false, ct);
            Assert.False(await receiver.DownloadAsync(provider.Id, item, Stream.Null, ct).ConfigureAwait(false));
            Assert.False(await receiver.CanReceiveAsync(provider.Id, item, ct).ConfigureAwait(false));

            FederationUpdateTransfer Transfer(Node node, IFederationTransport transport) =>
                new(node.Store, node.Sync, node, source, () => releases,
                    new FederationSignatures(NullLogger<FederationSignatures>.Instance), transport, TimeProvider.System,
                    NullLogger<FederationUpdateTransfer>.Instance);

            async Task AdvertiseAsync(FederationCatalog catalog)
            {
                var revision = await provider.Store.ReserveExchangeRevisionAsync(mirror.Id, linkId, ct).ConfigureAwait(false);
                var offer = FederationSignatures.Sign(issuer, mirror.Id, linkId, revision, DateTimeOffset.UtcNow, [catalog]);
                Assert.Equal(200, (await mirror.Sync.AcceptAsync(offer, ct).ConfigureAwait(false)).Status);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class UpdateTestChannel(FederationUpdateTransfer sender) : IFederationTransport
    {
        internal FederationSignedMessage? Envelope { get; private set; }
        internal Uri? PublicFile { get; set; }
        internal byte[] Bytes { get; set; } = [];
        internal Func<Task<bool>>? Revoke { get; set; }

        public Task<FederationReply<T>?> CallAsync<T>(Uri panel, string action, string? token, object? body,
            CancellationToken ct, int maxResponseBytes) => throw new NotSupportedException();

        public async Task<bool> DownloadAsync(HttpRequestMessage request, FederationCatalogItem item, Stream destination, CancellationToken ct)
        {
            Assert.Null(request.Headers.Authorization);
            var bytes = Bytes;
            if (PublicFile is not null)
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(PublicFile, request.RequestUri);
                Assert.Null(request.Content);
            }
            else
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("https://a.example.test/api/federation/exchange/update-file", request.RequestUri!.AbsoluteUri);
                Envelope = await request.Content!.ReadFromJsonAsync<FederationSignedMessage>(FederationProtocol.Json, ct)
                    .ConfigureAwait(false);
                var response = await SendAsync(Envelope!, ct).ConfigureAwait(false);
                if (response.Status != 200)
                {
                    return false;
                }

                bytes = response.Data;
            }

            if (Revoke is not null)
            {
                Assert.True(await Revoke().ConfigureAwait(false));
            }

            using var source = new MemoryStream(bytes);
            return await FederationTransport.CopyVerifiedAsync(source, destination, item, ct).ConfigureAwait(false);
        }

        internal async Task<(int Status, byte[] Data)> SendAsync(FederationSignedMessage request, CancellationToken ct)
        {
            using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
            var http = new DefaultHttpContext { RequestServices = services, RequestAborted = ct };
            http.Request.Scheme = "https";
            http.Request.Method = HttpMethods.Post;
            using var body = new MemoryStream();
            http.Response.Body = body;
            var result = await FederationUpdateTransfer.SendAsync(http, request, sender, ct).ConfigureAwait(false);
            await result.ExecuteAsync(http).ConfigureAwait(false);
            return (http.Response.StatusCode, body.ToArray());
        }
    }
}
