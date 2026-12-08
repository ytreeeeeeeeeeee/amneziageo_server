using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Status;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Core.Panel;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Routing.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

#pragma warning disable xUnit1030

namespace AmneziaGeo.Server.Tests;

public sealed class PanelCertificateTests
{
    [Fact]
    public void PublicDetailsIncludeTheWholeChainAndMatchTheServiceWidget()
    {
        using var files = new Certificates();
        var source = WebCertificate.Of(files.Chain, files.Key)!;
        var response = new PanelCertificates(source).Read();
        Assert.True(response.Enabled);
        Assert.Equal(3, response.Certificates.Count);
        var leaf = response.Certificates[0];
        Assert.Equal("panel.example.test", leaf.Name);
        Assert.Equal("CN=panel.example.test", leaf.Subject);
        Assert.Equal("CN=Test Intermediate", leaf.Issuer);
        Assert.Equal(["DNS:panel.example.test", "DNS:*.office.example.test", "IP:127.0.0.1", "IP:::1", "email:admin@example.test", "URI:https://panel.example.test/"], leaf.SubjectAlternativeNames);
        Assert.Equal("1.2.840.113549.1.1.1", leaf.KeyOid);
        Assert.Equal(2048, leaf.KeyBits);
        Assert.Equal(TimeSpan.Zero, leaf.NotBefore.Offset);
        Assert.Equal(TimeSpan.Zero, leaf.NotAfter.Offset);
        Assert.NotEmpty(leaf.SignatureAlgorithm);
        Assert.Matches("^[0-9A-F]{64}$", leaf.Sha256);
        var widget = ServiceCertificates.Read(files.Chain, NullLogger.Instance);
        Assert.Equal(widget.Name, leaf.Name);
        Assert.Equal(widget.Until, leaf.NotAfter);
        Assert.Equal(256, response.Certificates[1].KeyBits);
        Assert.Equal("CN=Test Root", response.Certificates[2].Subject);
    }

    [Theory]
    [InlineData("", HttpStatusCode.Unauthorized)]
    [InlineData("viewer", HttpStatusCode.Forbidden)]
    [InlineData("operator", HttpStatusCode.Forbidden)]
    [InlineData("password", HttpStatusCode.Forbidden)]
    public async Task EveryRouteRequiresPanelAdministrationRights(string role, HttpStatusCode expected)
    {
        using var files = new Certificates();
        await using var server = await Server.StartAsync(files).ConfigureAwait(false);
        foreach (var route in new[] { "", "leaf.pem", "chain.pem", "renew" })
        {
            using var response = await server.GetAsync(route, role, post: route == "renew").ConfigureAwait(false);
            Assert.Equal(expected, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            Assert.DoesNotContain("BEGIN CERTIFICATE", text);
            Assert.DoesNotContain("panel.example.test", text);
            Assert.DoesNotContain(files.Folder, text);
        }
    }

    [Fact]
    public async Task TlsDownloadsMatchTheServedLeafAndNeverExportPrivateKeysOrOtherPemText()
    {
        using var files = new Certificates();
        await using var server = await Server.StartAsync(files, secure: true).ConfigureAwait(false);
        using var info = await server.GetAsync("", "admin").ConfigureAwait(false);
        info.EnsureSuccessStatusCode();
        Assert.True(info.Headers.CacheControl!.NoStore);
        var data = (await info.Content.ReadFromJsonAsync<PanelCertificateResponse>().ConfigureAwait(false))!;
        Assert.Equal(server.ServedSha256, data.Certificates[0].Sha256);
        using var leaf = await server.GetAsync("leaf.pem", "admin").ConfigureAwait(false);
        using var chain = await server.GetAsync("chain.pem", "admin").ConfigureAwait(false);
        foreach (var (response, count, filename) in new[] { (leaf, 1, "panel-certificate.pem"), (chain, 3, "panel-chain.pem") })
        {
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Equal("application/x-pem-file", response.Content.Headers.ContentType!.MediaType);
            Assert.Contains(filename, response.Content.Headers.ContentDisposition!.ToString());
            var pem = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            Assert.DoesNotContain("PRIVATE KEY", pem);
            Assert.DoesNotContain("test preamble", pem);
            var certificates = new X509Certificate2Collection();
            try
            {
                certificates.ImportFromPem(pem);
                Assert.Equal(count, certificates.Count);
                Assert.All(certificates.Cast<X509Certificate2>(), one => Assert.False(one.HasPrivateKey));
                Assert.Equal(data.Certificates[0].Sha256, certificates[0].GetCertHashString(HashAlgorithmName.SHA256));
            }
            finally
            {
                foreach (var one in certificates)
                {
                    one.Dispose();
                }
            }
        }
    }

    [Fact]
    public async Task InspectionKeepsTheRunningIdentityWhenSavedSettingsOrQueryPathsDiffer()
    {
        using var files = new Certificates();
        using var other = new Certificates("other.example.test");
        await using var server = await Server.StartAsync(files, pending: other.Chain).ConfigureAwait(false);
        using var response = await server.GetAsync("?path=" + Uri.EscapeDataString(other.Chain), "admin").ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var data = (await response.Content.ReadFromJsonAsync<PanelCertificateResponse>().ConfigureAwait(false))!;
        Assert.Equal("panel.example.test", data.Certificates[0].Name);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        Assert.DoesNotContain(other.Folder, text);
        Assert.DoesNotContain("other.example.test", text);
    }

    [Fact]
    public void FileRenewalUpdatesDetailsAndPublicChainTogether()
    {
        using var files = new Certificates();
        var source = WebCertificate.Of(files.Chain, files.Key)!;
        var panel = new PanelCertificates(source);
        var before = panel.Read();
        files.Rotate("renewed.example.test");
        var after = panel.Read();
        Assert.NotEqual(before.Certificates[0].Sha256, after.Certificates[0].Sha256);
        Assert.Equal("renewed.example.test", after.Certificates[0].Name);
        using var exported = X509Certificate2.CreateFromPem(panel.PublicChain()[0]);
        Assert.Equal(source.Current().GetCertHashString(HashAlgorithmName.SHA256), exported.GetCertHashString(HashAlgorithmName.SHA256));
        Assert.Equal(after.Certificates[0].Sha256, exported.GetCertHashString(HashAlgorithmName.SHA256));
    }

    [Fact]
    public async Task AnUnavailableFileReturnsAnErrorWithoutLeakingPathsOrServingAnOldExport()
    {
        using var files = new Certificates();
        await using var server = await Server.StartAsync(files).ConfigureAwait(false);
        File.Delete(files.Chain);
        foreach (var route in new[] { "", "leaf.pem", "chain.pem" })
        {
            using var response = await server.GetAsync(route, "admin").ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            Assert.Contains("certificate-unreadable", text);
            Assert.DoesNotContain(files.Folder, text);
            Assert.DoesNotContain("PRIVATE KEY", text);
            Assert.DoesNotContain("BEGIN CERTIFICATE", text);
        }
    }

    [Fact]
    public async Task APlainPanelHasNoDownloadableCertificate()
    {
        await using var server = await Server.StartAsync(null).ConfigureAwait(false);
        using var response = await server.GetAsync("", "admin").ConfigureAwait(false);
        var data = (await response.Content.ReadFromJsonAsync<PanelCertificateResponse>().ConfigureAwait(false))!;
        Assert.False(data.Enabled);
        Assert.Empty(data.Certificates);
        foreach (var route in new[] { "leaf.pem", "chain.pem" })
        {
            using var missing = await server.GetAsync(route, "admin").ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
    }

    [Theory]
    [InlineData(0, false, false, HttpStatusCode.OK, "renewed")]
    [InlineData(0, true, false, HttpStatusCode.OK, "renewed")]
    [InlineData(0, true, true, HttpStatusCode.ServiceUnavailable, "certificate-unreadable")]
    [InlineData(1, false, false, HttpStatusCode.ServiceUnavailable, "certificate-renewal-failed")]
    public async Task RenewalRunsForTheActiveLineageAndReportsTheResult(int code, bool rotate, bool mismatchedKey,
        HttpStatusCode expected, string message)
    {
        using var files = new Certificates(managed: true);
        var commands = new CertbotStub(() =>
        {
            if (rotate)
            {
                files.Rotate("renewed.example.test", !mismatchedKey);
            }

            return new CommandResult(code, "output", "private diagnostic");
        });
        var renewal = new PanelCertificateRenewal(commands, files.Folder, "/usr/bin/certbot");
        await using var server = await Server.StartAsync(files, renewal: renewal).ConfigureAwait(false);
        using var info = await server.GetAsync("", "admin").ConfigureAwait(false);
        var before = (await info.Content.ReadFromJsonAsync<PanelCertificateResponse>().ConfigureAwait(false))!;
        Assert.True(before.CanRenew);

        using var renew = await server.GetAsync("renew?cert-name=other.example.test", "admin", post: true).ConfigureAwait(false);
        Assert.Equal(expected, renew.StatusCode);
        Assert.True(renew.Headers.CacheControl!.NoStore);
        var text = await renew.Content.ReadAsStringAsync().ConfigureAwait(false);
        Assert.Contains(message, text);
        Assert.DoesNotContain("private diagnostic", text);
        Assert.Equal("/usr/bin/certbot", commands.Executable);
        Assert.Equal(["renew", "--non-interactive", "--no-directory-hooks", "--config-dir", files.Folder, "--cert-name",
            Certificates.Lineage], commands.Arguments);

        if (expected == HttpStatusCode.OK)
        {
            using var payload = JsonDocument.Parse(text);
            Assert.Equal(rotate, payload.RootElement.GetProperty("renewed").GetBoolean());
            using var current = await server.GetAsync("", "admin").ConfigureAwait(false);
            var after = (await current.Content.ReadFromJsonAsync<PanelCertificateResponse>().ConfigureAwait(false))!;
            Assert.Equal(rotate, before.Certificates[0].Sha256 != after.Certificates[0].Sha256);
        }
    }

    [Theory]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    public async Task RenewalRequiresALocalCertbotLineage(bool managed, bool executable, bool renewalFile, bool matches)
    {
        using var files = new Certificates(managed: managed);
        if (!renewalFile)
        {
            File.Delete(files.Renewal);
        }
        else if (!matches)
        {
            File.WriteAllText(files.Renewal, "fullchain = /other/fullchain.pem\nprivkey = /other/privkey.pem");
        }

        var commands = new CertbotStub(() => new CommandResult(1, "unexpected call", ""));
        var renewal = new PanelCertificateRenewal(commands, files.Folder, executable ? "/usr/bin/certbot" : null);
        await using var server = await Server.StartAsync(files, renewal: renewal).ConfigureAwait(false);
        using var info = await server.GetAsync("", "admin").ConfigureAwait(false);
        var details = (await info.Content.ReadFromJsonAsync<PanelCertificateResponse>().ConfigureAwait(false))!;
        Assert.False(details.CanRenew);
        using var response = await server.GetAsync("renew", "admin", post: true).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Null(commands.Executable);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TlsRenewalUsesTheServingCatalogFiles(bool managed)
    {
        using var legacy = new Certificates(managed: true);
        using var catalog = new Certificates("catalog.example.test", managed: managed);
        if (!managed)
        {
            File.WriteAllText(catalog.Chain, File.ReadAllText(legacy.Chain) + "\n" + File.ReadAllText(legacy.Key));
        }

        var commands = new CertbotStub(() => new CommandResult(0, "", ""));
        var renewalRoot = managed ? catalog.Folder : legacy.Folder;
        var renewal = new PanelCertificateRenewal(commands, renewalRoot, "/usr/bin/certbot");
        await using var server = await Server.StartAsync(legacy, secure: true, renewal: renewal, catalog: catalog).ConfigureAwait(false);
        using var info = await server.GetAsync("", "admin").ConfigureAwait(false);
        info.EnsureSuccessStatusCode();
        var details = (await info.Content.ReadFromJsonAsync<PanelCertificateResponse>().ConfigureAwait(false))!;
        Assert.Equal(3, details.Certificates.Count);
        Assert.Equal(server.ServedSha256, details.Certificates[0].Sha256);
        Assert.Equal(managed, details.CanRenew);

        using var response = await server.GetAsync("renew", "admin", post: true).ConfigureAwait(false);
        Assert.Equal(managed ? HttpStatusCode.OK : HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(managed ? 1 : 0, commands.Calls);
        if (managed)
        {
            Assert.Equal(["renew", "--non-interactive", "--no-directory-hooks", "--config-dir", catalog.Folder,
                "--cert-name", Certificates.Lineage], commands.Arguments);
        }
    }

    [Fact]
    public async Task ConcurrentRenewalsShareOneCertbotInvocation()
    {
        using var files = new Certificates(managed: true);
        var running = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var commands = new CertbotStub(() => running.Task);
        var renewal = new PanelCertificateRenewal(commands, files.Folder, "/usr/bin/certbot");
        var certificates = new PanelCertificates(WebCertificate.Of(files.Chain, files.Key));
        var first = renewal.RenewAsync(certificates, NullLogger.Instance, CancellationToken.None);
        try
        {
            Assert.Equal(CertificateRenewalStatus.Busy,
                await renewal.RenewAsync(certificates, NullLogger.Instance, CancellationToken.None).ConfigureAwait(false));
        }
        finally
        {
            running.SetResult(new CommandResult(0, "", ""));
        }

        Assert.Equal(CertificateRenewalStatus.Unchanged, await first.ConfigureAwait(false));
        Assert.Equal(1, commands.Calls);
    }

    private sealed class CertbotStub(Func<Task<CommandResult>> complete) : IHostCommands
    {
        public string? Executable { get; private set; }
        public IReadOnlyList<string>? Arguments { get; private set; }
        public int Calls { get; private set; }

        public CertbotStub(Func<CommandResult> complete) : this(() => Task.FromResult(complete()))
        {
        }

        public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> arguments, string? input, CancellationToken ct)
        {
            Executable = file;
            Arguments = arguments;
            Calls++;
            return complete();
        }
    }

    [Theory]
    [InlineData(-20, -10)]
    [InlineData(10, 20)]
    public void InspectionRetainsExpiredOrFutureDates(int start, int end)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=clock.example.test", key, HashAlgorithmName.SHA256);
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(start), now.AddDays(end));
        var details = CertificateDetails.Of(certificate);
        Assert.Equal(new DateTimeOffset(certificate.NotBefore.ToUniversalTime()), details.NotBefore);
        Assert.Equal(new DateTimeOffset(certificate.NotAfter.ToUniversalTime()), details.NotAfter);
        Assert.Empty(details.SubjectAlternativeNames);
        Assert.Equal(256, details.KeyBits);
    }

    private sealed class Certificates : IDisposable
    {
        private readonly ECDsa _rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly ECDsa _issuerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly X509Certificate2 _root;
        private readonly X509Certificate2 _issuer;
        public string Folder { get; } = Directory.CreateTempSubdirectory("ag772-cert-").FullName;
        public const string Lineage = "panel.example.test-0001";
        private readonly bool _managed;
        private string Live => Path.Combine(Folder, "live", Lineage);
        public string Chain => _managed ? Path.Combine(Live, "fullchain.pem") : Path.Combine(Folder, "combined.pem");
        public string Key => _managed ? Path.Combine(Live, "privkey.pem") : Chain;
        public string Renewal => Path.Combine(Folder, "renewal", Lineage + ".conf");

        /// <summary>
        /// ctor
        /// </summary>
        public Certificates(string host = "panel.example.test", bool managed = false)
        {
            _managed = managed;
            if (managed)
            {
                Directory.CreateDirectory(Live);
                Directory.CreateDirectory(Path.Combine(Folder, "renewal"));
                File.WriteAllText(Renewal, $"fullchain = {Chain}\nprivkey = {Key}\n[renewalparams]\n");
            }
            var now = DateTimeOffset.UtcNow;
            var root = new CertificateRequest("CN=Test Root", _rootKey, HashAlgorithmName.SHA256);
            root.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            root.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            _root = root.CreateSelfSigned(now.AddDays(-30), now.AddYears(2));
            var issuer = new CertificateRequest(managed ? "CN=R13, O=Let's Encrypt" : "CN=Test Intermediate", _issuerKey, HashAlgorithmName.SHA256);
            issuer.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            issuer.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            using var intermediate = issuer.Create(_root, now.AddDays(-20), now.AddYears(1), RandomNumberGenerator.GetBytes(16));
            _issuer = intermediate.CopyWithPrivateKey(_issuerKey);
            Rotate(host);
        }

        public void Rotate(string host, bool writeKey = true)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=" + host, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(host);
            names.AddDnsName("*.office.example.test");
            names.AddIpAddress(IPAddress.Loopback);
            names.AddIpAddress(IPAddress.IPv6Loopback);
            names.AddEmailAddress("admin@example.test");
            names.AddUri(new Uri("https://" + host + "/"));
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
            var now = DateTimeOffset.UtcNow;
            using var leaf = request.Create(_issuer.SubjectName, X509SignatureGenerator.CreateForECDsa(_issuerKey),
                now.AddDays(-1), now.AddDays(30), RandomNumberGenerator.GetBytes(16));
            var certificates = leaf.ExportCertificatePem() + "\n" + _issuer.ExportCertificatePem() + "\n" + _root.ExportCertificatePem();
            if (_managed)
            {
                File.WriteAllText(Chain, certificates);
                if (writeKey)
                {
                    File.WriteAllText(Key, key.ExportPkcs8PrivateKeyPem());
                }

                return;
            }

            File.WriteAllText(Chain, "test preamble\n" + key.ExportPkcs8PrivateKeyPem() + "\n" + certificates);
        }

        public void Dispose()
        {
            _issuer.Dispose();
            _root.Dispose();
            _issuerKey.Dispose();
            _rootKey.Dispose();
            Directory.Delete(Folder, true);
        }
    }

    private sealed class Server(WebApplication app, HttpClient api, TokenIssuer issuer, ECDsa signing) : IAsyncDisposable
    {
        public string ServedSha256 { get; private set; } = "";

        public static async Task<Server> StartAsync(Certificates? files, bool secure = false, string pending = "",
            PanelCertificateRenewal? renewal = null, Certificates? catalog = null)
        {
            var certificate = files is null ? null : WebCertificate.Of(files.Chain, files.Key);
            var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var issuer = new TokenIssuer(signing, new AuthOptions());
            var selection = new CertificateSelection();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen =>
            {
                if (secure)
                {
                    ListenerTls.Secure(listen, selection, 0, _ => certificate?.Current());
                }
            }));
            builder.Services.AddSingleton<ITokenIssuer>(issuer);
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton(selection);
            builder.Services.AddSingleton(new PanelCertificates(certificate));
            builder.Services.AddSingleton(renewal ?? new PanelCertificateRenewal());
            builder.Services.AddSingleton(PanelDefaults.Settings with { Certificate = pending });
            var app = builder.Build();
            app.UseBearer();
            app.MapPanelCertificates();
            await app.StartAsync().ConfigureAwait(false);
            var address = new Uri(app.Urls.Single());
            var expected = certificate?.Current().GetCertHashString(HashAlgorithmName.SHA256);
            if (catalog is not null)
            {
                selection.Update([new CertificateBinding(1, TlsTransport.Tcp, "*", address.Port, "")],
                    new Dictionary<long, CertificateFiles> { [1] = new(catalog.Chain, catalog.Key) });
                using var leaf = X509Certificate2.CreateFromPemFile(catalog.Chain, catalog.Key);
                expected = leaf.GetCertHashString(HashAlgorithmName.SHA256);
            }

            var served = "";
            var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, leaf, _, _) =>
                {
                    served = leaf?.GetCertHashString(HashAlgorithmName.SHA256) ?? "";
                    return served == expected;
                },
            };
            var api = new HttpClient(handler) { BaseAddress = new Uri(app.Urls.Single() + "/api/panel/certificate/") };
            var server = new Server(app, api, issuer, signing);
            if (secure)
            {
                using var warm = await api.GetAsync("").ConfigureAwait(false);
                server.ServedSha256 = served;
            }
            return server;
        }

        public async Task<HttpResponseMessage> GetAsync(string path, string role, bool post = false)
        {
            using var request = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, path);
            if (role.Length > 0)
            {
                var scopes = role switch
                {
                    "admin" => Scopes.All,
                    "operator" => [Scopes.ReadState, Scopes.ManageClients],
                    "password" => [Scopes.ChangePassword],
                    _ => [Scopes.ReadState],
                };
                var token = issuer.Issue(new Principal(1, role, AuthScheme.Password, 1, scopes.ToHashSet(), role), DateTimeOffset.UtcNow);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
            return await api.SendAsync(request).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            api.Dispose();
            await app.StopAsync().ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
            issuer.Dispose();
            signing.Dispose();
        }
    }
}
