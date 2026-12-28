using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using AmneziaGeo.Server.Api.Auth;
using AmneziaGeo.Server.Api.Diagnostics;
using AmneziaGeo.Server.Auth;
using AmneziaGeo.Server.Core.Diagnostics;
using AmneziaGeo.Server.Dal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

#pragma warning disable xUnit1030

namespace AmneziaGeo.Server.Tests;

public sealed class JournalApiTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("journal-api-");

    public void Dispose()
    {
        Pools.ClearUnder(_folder.FullName);
        _folder.Delete(true);
    }

    [Fact]
    public async Task RecordingAndViewingLevelsAreIndependentAcrossRestarts()
    {
        var path = Path.Combine(_folder.FullName, JournalDefaults.FileName);
        var records = new JournalRecords(path);
        records.Prepare();
        var reference = Guid.NewGuid();
        var row = new JournalEntry(DateTimeOffset.UtcNow, "Error", "old", "early error", "", reference);
        records.Write([row, .. Enumerable.Repeat(row with { Level = "Information", Message = "earlier", Reference = null }, 510)]);

        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var auth = new AuthOptions();
        using var issuer = new TokenIssuer(signing, auth);
        var builder = Builder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton<ITokenIssuer>(issuer);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddServerDatabase(Path.Combine(_folder.FullName, "server.db"), auth);
        await using var app = builder.Build();
        app.UseBearer();
        app.MapDiagnostics();
        await app.StartAsync().ConfigureAwait(false);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/api/diagnostics/") };
        var logger = app.Services.GetRequiredService<ILogger<AccessHost>>();

        client.DefaultRequestHeaders.Authorization = Token(Scopes.ReadState);
        using var denied = await client.PutAsJsonAsync("log/level", new { minimumLevel = "Trace" }).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        client.DefaultRequestHeaders.Authorization = Token(Scopes.ManageAccess);
        Assert.Equal("Information", await MinimumAsync().ConfigureAwait(false));
        foreach (var bad in new[] { "None", "-1", "3", "Error, Trace", "invalid", "" })
        {
            using var invalid = await client.PutAsJsonAsync("log/level", new { minimumLevel = bad }).ConfigureAwait(false);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }

        using var wrong = await client.GetAsync("log?level=None").ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        logger.LogTrace("excluded trace");
        await SaveAsync("Trace").ConfigureAwait(false);
        logger.LogTrace("scheduled cleanup");
        logger.LogInformation("visible information");
        await SaveAsync("Warning").ConfigureAwait(false);
        logger.LogInformation("excluded information");
        logger.LogWarning("current warning");
        logger.LogError("current error");

        Assert.Equal("scheduled cleanup", Assert.Single(await ReadAsync("?level=Trace").ConfigureAwait(false)).Message);
        Assert.Equal("current warning", Assert.Single(await ReadAsync("?level=Warning").ConfigureAwait(false)).Message);
        var warnings = await ReadAsync("?level=Warning&orHigher=true").ConfigureAwait(false);
        Assert.Equal(["current error", "current warning", "early error"], warnings.Select(entry => entry.Message));
        var information = await ReadAsync("?level=Information&orHigher=true").ConfigureAwait(false);
        Assert.Equal(JournalDefaults.View, information.Length);
        Assert.Contains(information, entry => entry.Message == "visible information");
        Assert.DoesNotContain(information, entry => entry.Level == "Trace");
        var errors = await ReadAsync("?level=Error").ConfigureAwait(false);
        Assert.Equal(["current error", "early error"], errors.Select(entry => entry.Message));
        Assert.Equal("early error", Assert.Single(await ReadAsync($"?reference={reference}&level=Trace").ConfigureAwait(false)).Message);
        var all = await ReadAsync("").ConfigureAwait(false);
        Assert.Contains(all, entry => entry.Message == "visible information");
        Assert.DoesNotContain(all, entry => entry.Message.StartsWith("excluded", StringComparison.Ordinal));
        Assert.Equal("Warning", await MinimumAsync().ConfigureAwait(false));
        await app.StopAsync().ConfigureAwait(false);

        await using var restarted = Builder().Build();
        var journal = restarted.Services.GetRequiredService<PanelJournal>();
        Assert.Equal(LogLevel.Warning, journal.MinimumLevel);
        restarted.Services.GetRequiredService<ILogger<AccessHost>>().LogInformation("excluded on restart");
        Assert.DoesNotContain(journal.Latest(), entry => entry.Message == "excluded on restart");
        var persisted = records.Latest(600);
        Assert.Contains(persisted, entry => entry.Level == "Trace" && entry.Message == "scheduled cleanup");
        Assert.DoesNotContain(persisted, entry => entry.Message.StartsWith("excluded", StringComparison.Ordinal));
        Assert.Equal(2, records.Latest(500, "Error").Count);
        Assert.Equal(510, persisted.Count(entry => entry.Message == "earlier"));

        AuthenticationHeaderValue Token(string scope)
        {
            var principal = new Principal(1, "journal", AuthScheme.Password, 1, new HashSet<string> { scope }, "test");
            return new AuthenticationHeaderValue("Bearer", issuer.Issue(principal, DateTimeOffset.UtcNow));
        }

        async Task<JournalEntry[]> ReadAsync(string query) =>
            (await client.GetFromJsonAsync<JournalEntry[]>("log" + query).ConfigureAwait(false))!;

        async Task<string?> MinimumAsync() =>
            (await client.GetFromJsonAsync<JournalLevelRequest>("log/level").ConfigureAwait(false))!.MinimumLevel;

        async Task SaveAsync(string level)
        {
            using var result = await client.PutAsJsonAsync("log/level", new { minimumLevel = level }).ConfigureAwait(false);
            result.EnsureSuccessStatusCode();
        }
    }

    private WebApplicationBuilder Builder()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration["Database:Path"] = Path.Combine(_folder.FullName, "server.db");
        builder.Configuration["Logging:LogLevel:Default"] = "Information";
        builder.Logging.ClearProviders().AddFilter("Microsoft", LogLevel.Warning);
        return builder.AddJournal();
    }
}
