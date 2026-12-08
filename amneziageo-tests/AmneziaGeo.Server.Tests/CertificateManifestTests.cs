using System.Text.Json;
using AmneziaGeo.Server.Core.Tls;

namespace AmneziaGeo.Server.Tests;

public sealed class CertificateManifestTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("amneziageo-certificates-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void ResolvesPrivatePathsAndNormalizesBindings()
    {
        var manifest = Read("""
            {
              "version": 1,
              "certificates": {
                "1": { "chainPath": "certificates/leaf.pem", "keyPath": "certificates/key.pem" },
                "2": { "chainPath": "combined.pem" }
              },
              "bindings": [
                { "certificateId": 1, "transport": "tcp", "address": "[::ffff:192.0.2.1]", "port": 8445,
                  "serverName": "UPDATES.example.org." },
                { "certificateId": 2, "transport": "udp", "address": "[::]", "port": 443, "serverName": "" }
              ]
            }
            """);

        Assert.Equal(Path.Combine(_root.FullName, "certificates", "leaf.pem"), manifest.Files[1L].ChainPath);
        Assert.Equal(Path.Combine(_root.FullName, "certificates", "key.pem"), manifest.Files[1L].KeyPath);
        Assert.Equal(manifest.Files[2L].ChainPath, manifest.Files[2L].KeyPath);
        Assert.Equal(new CertificateBinding(1L, TlsTransport.Tcp, "192.0.2.1", 8445, "updates.example.org"), manifest.Bindings[0]);
        Assert.Equal(new CertificateBinding(2L, TlsTransport.Udp, "*", 443, ""), manifest.Bindings[1]);
        Assert.DoesNotContain("key.pem", JsonSerializer.Serialize(manifest.Files), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"version":2,"certificates":{},"bindings":[]}""")]
    [InlineData("""{"version":1,"certificates":{"0":{"chainPath":"a.pem"}},"bindings":[]}""")]
    [InlineData("""{"version":1,"certificates":{"01":{"chainPath":"a.pem"},"1":{"chainPath":"b.pem"}},"bindings":[]}""")]
    [InlineData("""{"version":1,"certificates":{"1":{"chainPath":" "}},"bindings":[]}""")]
    [InlineData("""{"version":1,"certificates":{},"bindings":[{"certificateId":2,"transport":"tcp","address":"*","port":8445,"serverName":""}]}""")]
    public void RefusesInvalidCatalogs(string json)
    {
        Assert.Throws<InvalidDataException>(() => Read(json));
    }

    [Theory]
    [InlineData("""{"version":1,"version":1,"certificates":{},"bindings":[]}""")]
    [InlineData("""{"version":1,"certificates":{"1":{"chainPath":"a.pem"},"1":{"chainPath":"b.pem"}},"bindings":[]}""")]
    [InlineData("""{"version":1,"certificates":{},"bindings":[{"certificateId":1,"address":"*","port":8445,"serverName":""}]}""")]
    [InlineData("""{"version":1,"certificates":{},"bindings":[{"certificateId":1,"transport":0,"address":"*","port":8445,"serverName":""}]}""")]
    public void RefusesAmbiguousJsonAndIncompleteBindings(string json)
    {
        Assert.Throws<JsonException>(() => Read(json));
    }

    private CertificateManifest Read(string json)
    {
        var path = Path.Combine(_root.FullName, "manifest.json");
        File.WriteAllText(path, json);
        return CertificateManifest.Read(path);
    }
}
