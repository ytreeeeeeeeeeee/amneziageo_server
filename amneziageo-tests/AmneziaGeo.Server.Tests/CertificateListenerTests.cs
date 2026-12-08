using CatalogCertificateFiles = AmneziaGeo.Server.Core.Tls.CertificateFiles;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AmneziaGeo.Server.Tests;

public sealed class CertificateListenerTests
{
    [Fact]
    public async Task PresentsAddressAndSniAssignmentsAndReloadsOnlyValidMaterial()
    {
        var root = Directory.CreateTempSubdirectory("ag794-tls-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        var port = FreePort();
        var legacy = Issue("Legacy", ["127.0.0.1", "::1"]);
        var wildcard = Issue("Wildcard", ["127.0.0.1", "::1"]);
        var local = Issue("Local", ["127.0.0.1"]);
        var named = Issue("Named", ["panel.ag794.test"]);
        var replacement = Issue("Replacement", ["panel.ag794.test"]);
        var builder = WebApplication.CreateSlimBuilder([]);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Path"] = Path.Combine(root.FullName, "server.db"),
            ["Auth:SigningKeyPath"] = Path.Combine(root.FullName, "signing.key"),
            ["Web:Listen:0"] = $"*:{port}",
            ["Web:Certificate"] = legacy.Files.ChainPath,
            ["Web:CertificateKey"] = legacy.Files.KeyPath,
        });
        builder.AddListening();
        builder.Services.AddServerAuth(builder.Configuration);
        var app = builder.Build();
        await using var lifetime = app.ConfigureAwait(false);
        app.MapGet("/first", () => "first");
        app.MapGet("/second", () => "second");
        app.MigrateDatabase();
        using var scope = app.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<CertificateCatalogStore>();
        var wildcardId = await AddAsync(wildcard.Files).ConfigureAwait(false);
        var localId = await AddAsync(local.Files).ConfigureAwait(false);
        var namedId = await AddAsync(named.Files).ConfigureAwait(false);
        var refresh = app.Services.GetRequiredService<CertificateCatalogRefresh>();
        await app.StartAsync(ct).ConfigureAwait(false);
        try
        {
            await VerifyAsync(IPAddress.Loopback, "before.ag794.test", legacy.Hash, "/first").ConfigureAwait(false);
            Assert.True((await store.BindAsync(new(wildcardId, TlsTransport.Tcp, "*", port, ""), ct).ConfigureAwait(false)).IsOk);
            Assert.True((await store.BindAsync(new(localId, TlsTransport.Tcp, "127.0.0.1", port, ""), ct).ConfigureAwait(false)).IsOk);
            Assert.True((await store.BindAsync(new(namedId, TlsTransport.Tcp, "*", port, "panel.ag794.test"), ct).ConfigureAwait(false)).IsOk);
            await refresh.RefreshAsync(ct).ConfigureAwait(false);

            await VerifyAsync(IPAddress.Loopback, "panel.ag794.test", named.Hash, "/first").ConfigureAwait(false);
            await VerifyAsync(IPAddress.Loopback, "panel.ag794.test", named.Hash, "/second").ConfigureAwait(false);
            await VerifyAsync(IPAddress.Loopback, "unknown.ag794.test", local.Hash, "/first").ConfigureAwait(false);
            await VerifyAsync(IPAddress.Loopback, "127.0.0.1", local.Hash, "/second").ConfigureAwait(false);
            if (Socket.OSSupportsIPv6)
            {
                await VerifyAsync(IPAddress.IPv6Loopback, "unknown.ag794.test", wildcard.Hash, "/first").ConfigureAwait(false);
                await VerifyAsync(IPAddress.IPv6Loopback, "panel.ag794.test", named.Hash, "/second").ConfigureAwait(false);
            }

            var heldKey = await File.ReadAllTextAsync(named.Files.KeyPath, ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(named.Files.KeyPath, "invalid", ct).ConfigureAwait(false);
            await refresh.RefreshAsync(ct).ConfigureAwait(false);
            await VerifyAsync(IPAddress.Loopback, "panel.ag794.test", named.Hash, "/first").ConfigureAwait(false);
            await File.WriteAllTextAsync(named.Files.KeyPath, heldKey, ct).ConfigureAwait(false);
            var outcome = await store.ReplaceAsync(namedId, "Replacement", replacement.Files.ChainPath,
                replacement.Files.KeyPath, ct).ConfigureAwait(false);
            Assert.True(outcome.IsOk, outcome.Message);
            await refresh.RefreshAsync(ct).ConfigureAwait(false);
            await VerifyAsync(IPAddress.Loopback, "panel.ag794.test", replacement.Hash, "/first").ConfigureAwait(false);
            await VerifyAsync(IPAddress.Loopback, "127.0.0.1", local.Hash, "/second").ConfigureAwait(false);
        }
        finally
        {
            await app.StopAsync(CancellationToken.None).ConfigureAwait(false);
            root.Delete(recursive: true);
        }

        (CatalogCertificateFiles Files, string Hash) Issue(string caption, IReadOnlyList<string> identities)
        {
            var now = DateTimeOffset.UtcNow;
            var material = CertificateMaterial.Issue(caption, identities, 1, now);
            using var certificate = material.Load(now);
            var chain = Path.Combine(root.FullName, caption + ".pem");
            var key = Path.Combine(root.FullName, caption + ".key");
            File.WriteAllText(chain, material.Chain);
            File.WriteAllText(key, material.PrivateKey);
            return (new CatalogCertificateFiles(chain, key), certificate.GetCertHashString(HashAlgorithmName.SHA256));
        }

        async Task<long> AddAsync(CatalogCertificateFiles files)
        {
            var result = await store.AddAsync(Path.GetFileNameWithoutExtension(files.ChainPath),
                files.ChainPath, files.KeyPath, ct).ConfigureAwait(false);
            Assert.True(result.IsOk, result.Message);
            return result.Record!.Id;
        }

        async Task VerifyAsync(IPAddress address, string name, string hash, string path)
        {
            using var client = new TcpClient(address.AddressFamily);
            await client.ConnectAsync(address, port, ct).ConfigureAwait(false);
            using var tls = new SslStream(client.GetStream());
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = name,
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    certificate?.GetCertHashString(HashAlgorithmName.SHA256) == hash,
            }, ct).ConfigureAwait(false);
            var request = System.Text.Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: {name}\r\nConnection: close\r\n\r\n");
            await tls.WriteAsync(request, ct).ConfigureAwait(false);
            using var reader = new StreamReader(tls);
            var answer = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            Assert.StartsWith("HTTP/1.1 200", answer, StringComparison.Ordinal);
            Assert.Contains(path[1..], answer, StringComparison.Ordinal);
        }
    }

    private static int FreePort()
    {
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        return ((IPEndPoint)reservation.LocalEndpoint).Port;
    }
}
