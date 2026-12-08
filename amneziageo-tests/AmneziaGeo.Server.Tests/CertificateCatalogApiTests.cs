using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Web;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Core.Tls;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

#pragma warning disable xUnit1030

namespace AmneziaGeo.Server.Tests;

public sealed class CertificateCatalogApiTests
{
    [Fact]
    public async Task AdminIssuesInspectsExportsAndMovesAnAssignmentAtomically()
    {
        await using var site = await Site.StartAsync().ConfigureAwait(false);
        var first = await site.IssueAsync("First").ConfigureAwait(false);
        var second = await site.IssueAsync("Second").ConfigureAwait(false);
        using var inspected = await site.SendAsync(HttpMethod.Get, first.ToString()).ConfigureAwait(false);
        using var detail = await InspectOkAsync(inspected).ConfigureAwait(false);
        var chain = detail.RootElement.GetProperty("record").GetProperty("chainPath").GetString()!;
        Assert.Contains("tls-certificates", chain, StringComparison.Ordinal);
        Assert.DoesNotContain("key.pem", detail.RootElement.GetRawText());
        var leaf = detail.RootElement.GetProperty("certificates")[0];
        Assert.Equal(["DNS:front.example.test", "IP:192.0.2.10", "IP:2001:db8::10"],
            leaf.GetProperty("subjectAlternativeNames").EnumerateArray().Select(one => one.GetString()));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(Path.GetDirectoryName(chain)!, "key.pem")));
        }

        using var exported = await site.SendAsync(HttpMethod.Get, $"{first}/chain.pem").ConfigureAwait(false);
        exported.EnsureSuccessStatusCode();
        var pem = await exported.Content.ReadAsStringAsync().ConfigureAwait(false);
        Assert.Contains("BEGIN CERTIFICATE", pem);
        Assert.DoesNotContain("PRIVATE KEY", pem);

        using var bind = await site.SendAsync(HttpMethod.Post, "bindings", Binding(first)).ConfigureAwait(false);
        bind.EnsureSuccessStatusCode();
        using var collision = await site.SendAsync(HttpMethod.Post, "bindings", Binding(second)).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        using var busy = await site.SendAsync(HttpMethod.Delete, first.ToString()).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        using var held = JsonDocument.Parse(await busy.Content.ReadAsStringAsync().ConfigureAwait(false));
        Assert.Equal(first, held.RootElement.GetProperty("bindings")[0].GetProperty("certificateId").GetInt64());

        using var move = await site.SendAsync(HttpMethod.Post, "bindings", Binding(second, first)).ConfigureAwait(false);
        move.EnsureSuccessStatusCode();
        using var remove = await site.SendAsync(HttpMethod.Delete, first.ToString()).ConfigureAwait(false);
        remove.EnsureSuccessStatusCode();
        using var stale = await site.SendAsync(HttpMethod.Delete, "bindings", Binding(first)).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var list = await site.SendAsync(HttpMethod.Get, "").ConfigureAwait(false);
        using var index = await InspectOkAsync(list).ConfigureAwait(false);
        Assert.Single(index.RootElement.GetProperty("certificates").EnumerateArray());
        var current = Assert.Single(index.RootElement.GetProperty("bindings").EnumerateArray());
        Assert.Equal(second, current.GetProperty("certificateId").GetInt64());
        Assert.Equal("quic", current.GetProperty("transport").GetString());
        Assert.Equal("2001:db8::10", current.GetProperty("address").GetString());
        using var unbind = await site.SendAsync(HttpMethod.Delete, "bindings", Binding(second)).ConfigureAwait(false);
        unbind.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task ACombinedPemMayBeLinkedAndARejectedReplacementKeepsTheOriginalFiles()
    {
        await using var site = await Site.StartAsync().ConfigureAwait(false);
        var material = CertificateMaterial.Issue("Combined", ["front.example.test"], 10, DateTimeOffset.UtcNow);
        var combined = Path.Combine(site.Folder, "combined.pem");
        await File.WriteAllTextAsync(combined, $"{material.Chain}\n{material.PrivateKey}").ConfigureAwait(false);
        using var created = await site.SendAsync(HttpMethod.Post, "", new { Name = "Combined", ChainPath = combined }).ConfigureAwait(false);
        using var result = await InspectOkAsync(created).ConfigureAwait(false);
        var record = result.RootElement.GetProperty("record");
        var id = record.GetProperty("id").GetInt64();
        Assert.False(record.TryGetProperty("keyPath", out _));

        var another = CertificateMaterial.Issue("Other", ["front.example.test"], 10, DateTimeOffset.UtcNow);
        var wrongKey = Path.Combine(site.Folder, "wrong.key");
        await File.WriteAllTextAsync(wrongKey, another.PrivateKey).ConfigureAwait(false);
        using var replaced = await site.SendAsync(HttpMethod.Put, id.ToString(),
            new { Name = "Wrong", ChainPath = combined, KeyPath = wrongKey }).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.BadRequest, replaced.StatusCode);
        Assert.DoesNotContain(wrongKey, await replaced.Content.ReadAsStringAsync().ConfigureAwait(false));

        using var download = await site.SendAsync(HttpMethod.Get, $"{id}/leaf.pem").ConfigureAwait(false);
        download.EnsureSuccessStatusCode();
        Assert.DoesNotContain("PRIVATE KEY", await download.Content.ReadAsStringAsync().ConfigureAwait(false));
        using var current = await site.SendAsync(HttpMethod.Get, id.ToString()).ConfigureAwait(false);
        using var stored = await InspectOkAsync(current).ConfigureAwait(false);
        Assert.Equal("Combined", stored.RootElement.GetProperty("record").GetProperty("name").GetString());
    }

    [Fact]
    public async Task OversizedCertificateFilesAreReportedWithoutReturningTheirContents()
    {
        await using var site = await Site.StartAsync().ConfigureAwait(false);
        var id = await site.IssueAsync("Original").ConfigureAwait(false);
        using var inspected = await site.SendAsync(HttpMethod.Get, id.ToString()).ConfigureAwait(false);
        using var stored = await InspectOkAsync(inspected).ConfigureAwait(false);
        var chain = stored.RootElement.GetProperty("record").GetProperty("chainPath").GetString()!;
        await File.WriteAllTextAsync(chain, new string('X', 64 * 1024 + 1)).ConfigureAwait(false);
        foreach (var route in new[] { id.ToString(), $"{id}/chain.pem" })
        {
            using var refused = await site.SendAsync(HttpMethod.Get, route).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            var contents = await refused.Content.ReadAsStringAsync().ConfigureAwait(false);
            Assert.Contains("certificate-unreadable", contents);
            Assert.DoesNotContain(chain, contents);
            Assert.DoesNotContain(new string('X', 20), contents);
        }
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task CatalogueRoutesRequireAccessManagement(bool viewer, HttpStatusCode expected)
    {
        await using var site = await Site.StartAsync().ConfigureAwait(false);
        (HttpMethod Method, string Route, object? Body)[] actions =
        [
            (HttpMethod.Get, "", null),
            (HttpMethod.Get, "1", null),
            (HttpMethod.Get, "1/leaf.pem", null),
            (HttpMethod.Get, "1/chain.pem", null),
            (HttpMethod.Post, "", new { }),
            (HttpMethod.Post, "self-signed", new { }),
            (HttpMethod.Put, "1", new { }),
            (HttpMethod.Delete, "1", null),
            (HttpMethod.Post, "bindings", Binding(1)),
            (HttpMethod.Delete, "bindings", Binding(1)),
        ];

        foreach (var (method, route, body) in actions)
        {
            using var response = await site.SendAsync(method, route, body, viewer ? "viewer" : "").ConfigureAwait(false);
            Assert.Equal(expected, response.StatusCode);
            Assert.DoesNotContain(site.Folder, await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        }
    }

    private static object Binding(long id, long? expected = null) =>
        new { CertificateId = id, Transport = "quic", Address = "2001:0db8::10", Port = 443, ServerName = "FRONT.example.test", ExpectedCertificateId = expected };

    private static async Task<JsonDocument> InspectOkAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl!.NoStore);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
    }

    private sealed class Site(WebApplication app, HttpClient client, TokenIssuer issuer, ECDsa signing, string folder) : IAsyncDisposable
    {
        public string Folder { get; } = folder;

        public static async Task<Site> StartAsync()
        {
            var directory = Directory.CreateTempSubdirectory("ag794-api-").FullName;
            var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var auth = new AuthOptions();
            var issuer = new TokenIssuer(signing, auth);
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            builder.Services.AddSingleton<ITokenIssuer>(issuer);
            builder.Services.AddSingleton(auth);
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddServerDatabase(Path.Combine(directory, "server.db"), auth);
            var app = builder.Build();
            using (var scope = app.Services.CreateScope())
            {
                await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync().ConfigureAwait(false);
            }

            app.UseBearer();
            app.MapCertificateCatalog();
            await app.StartAsync().ConfigureAwait(false);
            return new Site(app, new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/api/panel/certificates/") }, issuer, signing, directory);
        }

        public async Task<long> IssueAsync(string name)
        {
            using var issued = await SendAsync(HttpMethod.Post, "self-signed",
                new { Name = name, Identities = new[] { "front.example.test", "192.0.2.10", "2001:db8::10" }, Days = 5 }).ConfigureAwait(false);
            using var data = await InspectOkAsync(issued).ConfigureAwait(false);
            return data.RootElement.GetProperty("record").GetProperty("id").GetInt64();
        }

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string route, object? body = null, string role = "admin")
        {
            using var request = new HttpRequestMessage(method, route);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            if (role.Length > 0)
            {
                var scopes = role == "admin" ? Scopes.All.ToHashSet() : new HashSet<string> { Scopes.ReadState };
                var token = issuer.Issue(new Principal(1, role, AuthScheme.Password, 1, scopes, role), DateTimeOffset.UtcNow);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            return await client.SendAsync(request).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await app.StopAsync().ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
            issuer.Dispose();
            signing.Dispose();
            Directory.Delete(Folder, true);
        }
    }
}
