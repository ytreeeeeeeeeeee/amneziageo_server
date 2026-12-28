using System.Buffers.Binary;
using System.Buffers.Text;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using AmneziaGeo.Server.Api.Federation;
using AmneziaGeo.Server.Api.Subscriptions;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;

namespace AmneziaGeo.Server.Tests;

public sealed class FederationReplicaFeedTests
{
    [Theory]
    [InlineData("origin.example.test", false)]
    [InlineData("2001:db8::1", true)]
    public void ReadsOneGeneratedProfileWithoutChangingItsLink(string host, bool awg)
    {
        var endpoint = Endpoint() with
        {
            Host = host,
            Obfuscation = awg ? new ObfuscationSettings { H1 = "5", H2 = "6", H3 = "7", H4 = "8" } : new ObfuscationSettings(),
        };
        var client = ClientDefaults.Fresh(endpoint.Id, "first") with { Address = ["10.0.0.2/32"] };
        var link = ClientLink.Link(endpoint, client);
        var body = Body(link);

        Assert.True(FederationReplicaFeeds.Eligible(client, endpoint));
        Assert.True(FederationReplicaFeeds.ValidBody(body));
        Assert.Equal(link, FederationReplicaFeeds.Link(body));
        Assert.False(FederationReplicaFeeds.ValidBody(Body(link + "\n" + link)));
        Assert.False(FederationReplicaFeeds.ValidBody(Body(link + "\n")));
    }

    [Fact]
    public void ExpandedBodyKeepsTheOriginalLinkOrderAndBindsEachMember()
    {
        var endpoint = Endpoint();
        var first = ClientDefaults.Fresh(endpoint.Id, "first") with { Address = ["10.0.0.2/32"] };
        var second = ClientDefaults.Fresh(endpoint.Id, "second") with { Address = ["10.0.0.3/32"] };
        var links = new[] { ClientLink.Link(endpoint, second), ClientLink.Link(endpoint, first) };
        var body = Body(string.Join('\n', links));
        var digest = Base64Url.EncodeToString(new byte[32]);
        var document = new FederationReplicaDocument(digest, body, [27, 11]);

        Assert.Equal(links, FederationReplicaFormat.Links(body, [27, 11]));
        Assert.Null(FederationReplicaFormat.Links(body, [27, 27]));
        Assert.Null(FederationReplicaFormat.Links(body, [27]));
        Assert.Null(FederationReplicaFormat.Links(body, [27, 0]));
        Assert.Null(FederationReplicaFormat.Links(Body(links[0] + "\\ninvalid"), [27, 11]));
        Assert.False(FederationReplicaSync.ValidDocuments([document]));
        Assert.True(FederationReplicaSync.ValidDocuments([document], FederationReplicaSync.ExpandedVersion));
        Assert.False(FederationReplicaSync.ValidDocuments([document with { Role = "updates" }], FederationReplicaSync.ExpandedVersion));
        Assert.False(FederationReplicaSync.ValidDocuments(
            [document, document with { Role = "configs" }], FederationReplicaSync.ExpandedVersion));
    }

    [Fact]
    public void RejectsWrongFramingBrokenCompressionAndOversize()
    {
        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, 1);
        var invalidArchive = size.Concat(new byte[] { 0xFF, 0xFF, 0xFF }).ToArray();

        Assert.False(FederationReplicaFeeds.ValidBody(null));
        Assert.False(FederationReplicaFeeds.ValidBody(Body("wireguard://another-format")));
        Assert.False(FederationReplicaFeeds.ValidBody(Body("vpn://a.b")));
        Assert.False(FederationReplicaFeeds.ValidBody(Body("vpn://" + Base64Url.EncodeToString(invalidArchive))));
        Assert.False(FederationReplicaFeeds.ValidBody(Body(Link("{}", int.MaxValue))));
        Assert.False(FederationReplicaFeeds.ValidBody(Body(Link("{}", 1))));
        Assert.False(FederationReplicaFeeds.ValidBody(Body(Link("{}", 3))));
        Assert.False(FederationReplicaFeeds.ValidBody(Body(Link("{}", 2))));
        Assert.False(FederationReplicaFeeds.ValidBody(new string('A', FederationReplicaSync.MaxDocumentBytes + 1)));
    }

    [Theory]
    [InlineData("PostUp = true")]
    [InlineData("MTU = 1320\nMTU = 1280")]
    [InlineData("[Unrecognized]")]
    public void RejectsUnsupportedConfigurationLines(string line)
    {
        var endpoint = Endpoint();
        var client = ClientDefaults.Fresh(endpoint.Id, "first") with { Address = ["10.0.0.2/32"] };
        var original = ClientLink.Link(endpoint, client);
        var bytes = Base64Url.DecodeFromChars(original.AsSpan("vpn://".Length));
        using var buffer = new MemoryStream(bytes, sizeof(int), bytes.Length - sizeof(int));
        using var archive = new ZLibStream(buffer, CompressionMode.Decompress);
        var profile = JsonNode.Parse(archive)!;
        var settings = profile["containers"]![0]!["wireguard"]!;
        var last = JsonNode.Parse(settings["last_config"]!.GetValue<string>())!;
        last["config"] = last["config"]!.GetValue<string>().Insert("[Interface]".Length + 1, line + "\n");
        settings["last_config"] = last.ToJsonString();
        var json = profile.ToJsonString();

        Assert.False(FederationReplicaFeeds.ValidBody(Body(Link(json, Encoding.UTF8.GetByteCount(json)))));
    }

    [Fact]
    public void AcceptsOnlyAnActiveLocalExportableConfig()
    {
        var endpoint = Endpoint();
        var client = ClientDefaults.Fresh(endpoint.Id, "first") with { Address = ["10.0.0.2/32"] };
        Assert.False(FederationReplicaFeeds.Eligible(client with { IsEnabled = false }, endpoint));
        Assert.False(FederationReplicaFeeds.Eligible(client with { PrivateKey = string.Empty }, endpoint));
        Assert.False(FederationReplicaFeeds.Eligible(client with { SubscriptionId = string.Empty }, endpoint));
        Assert.False(FederationReplicaFeeds.Eligible(client, endpoint with { Id = 2 }));
        Assert.False(FederationReplicaFeeds.Eligible(client, endpoint with { IsEnabled = false }));
        Assert.False(FederationReplicaFeeds.Eligible(client, endpoint with { Host = string.Empty }));
    }

    private static string Body(string link) => Convert.ToBase64String(Encoding.UTF8.GetBytes(link));

    private static ServerConfig Endpoint() => new()
    {
        Id = 1,
        Name = "wg0",
        Host = "origin.example.test",
        ListenPort = 51820,
        PublicKey = Curve25519.Create().PublicKey,
    };

    private static string Link(string json, int length)
    {
        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, length);
        using var output = new MemoryStream();
        output.Write(size);
        using (var zlib = new ZLibStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            zlib.Write(Encoding.UTF8.GetBytes(json));
        }

        return "vpn://" + Base64Url.EncodeToString(output.ToArray());
    }
}
