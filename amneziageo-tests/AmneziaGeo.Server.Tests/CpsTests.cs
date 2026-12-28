using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using AmneziaGeo.Server.Api.Clients;
using AmneziaGeo.Server.Api.Configs;
using AmneziaGeo.Server.Api.Outbounds;
using AmneziaGeo.Server.Awg.Config;
using AmneziaGeo.Server.Core.Crypto;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Outbound;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AmneziaGeo.Server.Tests;

public class CpsTests
{
    [Fact]
    public void FreshInterfacesHaveDistinctQuicSignatures()
    {
        var first = ConfigDefaults.Fresh("awg1");
        var second = ConfigDefaults.Fresh("awg2");

        Assert.Equal(QuicSignature.Profile, first.CpsProfile);
        Assert.NotNull(first.Obfuscation.I1);
        Assert.NotEqual(first.Obfuscation.I1, second.Obfuscation.I1);
        Assert.True(CpsPacket.IsValid(first.Obfuscation.I1));
        Assert.True(first.Obfuscation.I1.Length < 1024);
        Assert.Equal(1, first.Obfuscation.Jc);
        Assert.All(new[] { first.Obfuscation.I2, first.Obfuscation.I3, first.Obfuscation.I4, first.Obfuscation.I5 }, Assert.Null);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<b 0x00Aaff><r 22><rc 8><rd 5><t><c>")]
    [InlineData("<r 0><r +12>")]
    [InlineData(" <b 0x01> <t> ")]
    [InlineData("\"<b 0x01><r 12>\"")]
    [InlineData("'<b 0x01><r 12>'")]
    public void SupportedExistingTagsRemainValid(string? value)
    {
        Assert.True(CpsPacket.IsValid(value));
    }

    [Theory]
    [InlineData("<b 0x0>")]
    [InlineData("<b 0xgg>")]
    [InlineData("<b 01>")]
    [InlineData("<r -1>")]
    [InlineData("<r 2147483648>")]
    [InlineData("<r 65508>")]
    [InlineData("<r 65507><t>")]
    [InlineData("<rc many>")]
    [InlineData("<rd 10")]
    [InlineData("<t 1>")]
    [InlineData("<unknown 1>")]
    [InlineData("before<r 12>")]
    public void InvalidOrExcessiveDescriptionsAreRefused(string value)
    {
        var shape = ConfigDefaults.Obfuscation() with { I1 = value };

        Assert.Equal("bad-special", ConfigRules.CheckObfuscation(shape)!.Code);
    }

    [Fact]
    public void DescriptionTagAndPacketLimitsAreIndependent()
    {
        Assert.True(CpsPacket.IsValid("<r 65507>"));
        Assert.True(CpsPacket.IsValid(string.Concat(Enumerable.Repeat("<t>", 341))));
        Assert.True(CpsPacket.IsValid(string.Concat(Enumerable.Repeat("<r 1>", CpsPacket.MaxTags))));
        Assert.False(CpsPacket.IsValid(string.Concat(Enumerable.Repeat("<r 1>", CpsPacket.MaxTags + 1))));
        Assert.False(CpsPacket.IsValid(new string(' ', ConfigRules.MaxSpecialLength) + "<t>"));
    }

    [Fact]
    public async Task AllFiveFullSignaturesRoundTripThroughStorageAndImport()
    {
        using var bench = new Bench();
        var signatures = Enumerable.Range(1, 5).Select(value => "<b 0x" + new string((char)('a' + value), 2400) + ">").ToArray();
        var fresh = ConfigDefaults.Fresh("awg1");
        var shape = fresh.Obfuscation with
        {
            I1 = signatures[0], I2 = signatures[1], I3 = signatures[2], I4 = signatures[3], I5 = signatures[4],
        };
        var draft = fresh with { Obfuscation = shape };

        Assert.Null(ConfigRules.Check(draft));
        var added = await bench.Configs.AddAsync(draft, default).ConfigureAwait(false);
        Assert.True(added.IsOk);
        var stored = await bench.Configs.FindAsync(added.Record!.Id, default).ConfigureAwait(false);
        Assert.Equal(shape, stored!.Obfuscation);

        var text = "[Interface]\nPrivateKey = " + fresh.PrivateKey + "\nAddress = 10.8.0.1/24\n" +
            string.Join("\n", signatures.Select((signature, index) => "I" + (index + 1) + " = " + signature));
        var imported = ConfigImport.Read(text, "awg2");
        Assert.Null(imported.Fault);
        Assert.Null(imported.Config!.CpsProfile);
        Assert.Equal(signatures, new[] { imported.Config.Obfuscation.I1, imported.Config.Obfuscation.I2,
            imported.Config.Obfuscation.I3, imported.Config.Obfuscation.I4, imported.Config.Obfuscation.I5 });
    }

    [Fact]
    public void AnImportWithoutASignatureKeepsItEmpty()
    {
        var fresh = ConfigDefaults.Fresh("awg1");
        var imported = ConfigImport.Read("[Interface]\nPrivateKey = " + fresh.PrivateKey + "\nAddress = 10.8.0.1/24\n", "awg2");

        Assert.Null(imported.Fault);
        Assert.Null(imported.Config!.Obfuscation.I1);
        Assert.True(ConfigRules.IsPlain(imported.Config.Obfuscation));
    }

    [Theory]
    [InlineData("quic")]
    [InlineData("stun")]
    [InlineData("sip")]
    [InlineData("dns")]
    public async Task TheApiKeepsPresetAndFullSignaturesInClientExports(string profile)
    {
        using var bench = new Bench();
        await using var app = await PlainWireGuardApiTests.CreateAsync(bench).ConfigureAwait(false);
        using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var fresh = (await api.GetFromJsonAsync<ConfigResponse>("/api/configs/draft?name=awg828").ConfigureAwait(false))!;
        var shape = ConfigAnswers.Settings(fresh.Obfuscation);
        Assert.Equal(QuicSignature.Profile, fresh.Obfuscation.CpsProfile);
        Assert.NotNull(shape.I1);
        if (profile != QuicSignature.Profile)
        {
            var url = $"/api/configs/cps/{profile}";
            using var generated = await api.PostAsync(url, null).ConfigureAwait(false);
            generated.EnsureSuccessStatusCode();
            var signature = await generated.Content.ReadFromJsonAsync<SignatureResponse>().ConfigureAwait(false);
            shape = shape with { I1 = signature!.I1 };
        }

        var config = ConfigDefaults.Fresh("awg828") with
        {
            Host = "vpn.example",
            IsEnabled = false,
            Obfuscation = shape,
            CpsProfile = profile,
        };
        var body = Request(config);
        using var created = await api.PostAsJsonAsync("/api/configs", body).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var saved = (await created.Content.ReadFromJsonAsync<ConfigResponse>().ConfigureAwait(false))!;
        var endpoint = $"/api/configs/{saved.Id}";
        var reopened = await api.GetFromJsonAsync<ConfigResponse>(endpoint).ConfigureAwait(false);
        Assert.Equal(profile, reopened!.Obfuscation.CpsProfile);
        var stored = ConfigAnswers.Settings(reopened.Obfuscation);
        Assert.Equal(shape, stored);
        var pair = Curve25519.Create();
        using var made = await api.PostAsJsonAsync("/api/clients", new ClientRequest(saved.Id, "cps-client",
            pair.PrivateKey, pair.PublicKey, "", ["10.8.0.2/32"], false, "")).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        var client = (await made.Content.ReadFromJsonAsync<ClientResponse>().ConfigureAwait(false))!;
        var exported = (await api.GetFromJsonAsync<ClientConfigResponse>($"/api/clients/{client.Id}/config").ConfigureAwait(false))!;
        Assert.Contains("I1 = " + shape.I1, exported.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("CpsProfile", exported.Text, StringComparison.OrdinalIgnoreCase);
        Assert.InRange(Encoding.UTF8.GetByteCount(exported.Text), 1, 2953);
        Assert.InRange(Encoding.UTF8.GetByteCount(exported.Link), 1, 2953);

        var full = "<b 0x" + new string('a', 2400) + ">";
        var changed = shape with { I1 = full, I2 = full, I3 = full, I4 = full, I5 = full };
        using var updated = await api.PutAsJsonAsync($"/api/configs/{saved.Id}", body with
        {
            Obfuscation = ConfigAnswers.Obfuscation(changed, true, "custom"),
        }).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var read = (await api.GetFromJsonAsync<ConfigResponse>($"/api/configs/{saved.Id}").ConfigureAwait(false))!;
        Assert.Equal(changed, ConfigAnswers.Settings(read.Obfuscation));
        Assert.Equal("custom", read.Obfuscation.CpsProfile);
        var fullExport = (await api.GetFromJsonAsync<ClientConfigResponse>($"/api/clients/{client.Id}/config").ConfigureAwait(false))!;
        foreach (var index in Enumerable.Range(1, 5))
        {
            Assert.Contains("I" + index + " = " + full, fullExport.Text, StringComparison.Ordinal);
        }

        using var restored = await api.PutAsJsonAsync(endpoint, body).ConfigureAwait(false);
        restored.EnsureSuccessStatusCode();
        var afterEdit = await api.GetFromJsonAsync<ConfigResponse>(endpoint).ConfigureAwait(false);
        Assert.Equal(profile, afterEdit!.Obfuscation.CpsProfile);
        var afterShape = ConfigAnswers.Settings(afterEdit.Obfuscation);
        Assert.Equal(shape, afterShape);
        var exportUrl = $"/api/clients/{client.Id}/config";
        var afterExport = await api.GetFromJsonAsync<ClientConfigResponse>(exportUrl).ConfigureAwait(false);
        Assert.Equal(exported.Text, afterExport!.Text);
    }

    [Theory]
    [InlineData("quic")]
    [InlineData("stun")]
    [InlineData("sip")]
    [InlineData("dns")]
    public async Task ProfileGenerationAndOutboundStorageKeepTheExactSignature(string profile)
    {
        using var bench = new Bench();
        await using var app = await PlainWireGuardApiTests.CreateAsync(bench, configure: one => one.MapOutbounds()).ConfigureAwait(false);
        using var api = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var configUrl = $"/api/configs/cps/{profile}";
        var outboundUrl = $"/api/outbounds/cps/{profile}";
        using var configProfile = await api.PostAsync(configUrl, null).ConfigureAwait(false);
        using var outboundProfile = await api.PostAsync(outboundUrl, null).ConfigureAwait(false);
        configProfile.EnsureSuccessStatusCode();
        outboundProfile.EnsureSuccessStatusCode();
        var configI1 = (await configProfile.Content.ReadFromJsonAsync<SignatureResponse>().ConfigureAwait(false))!.I1;
        var outboundI1 = (await outboundProfile.Content.ReadFromJsonAsync<SignatureResponse>().ConfigureAwait(false))!.I1;
        if (profile == QuicSignature.Profile)
        {
            Assert.NotEqual(configI1, outboundI1);
        }
        else
        {
            Assert.Equal(configI1, outboundI1);
            Assert.Contains("<r", configI1, StringComparison.Ordinal);
        }

        Assert.True(CpsPacket.IsValid(configI1));
        Assert.True(CpsPacket.IsValid(outboundI1));

        var host = Curve25519.Create();
        var client = Curve25519.Create();
        var settings = ConfigDefaults.Plain() with { I1 = outboundI1 };
        var body = new
        {
            Kind = OutboundKind.Wg, IsEnabled = false,
            Name = "awgout829", Host = "vpn.example", Port = 51820,
            PrivateKey = client.PrivateKey, PeerKey = host.PublicKey, Address = new[] { "10.83.0.2/32" },
            Mtu = 1330, Keepalive = 25, ClosePrivate = true,
            Obfuscation = ConfigAnswers.Obfuscation(settings, true, profile),
        };
        using var made = await api.PostAsJsonAsync("/api/outbounds", body).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        var saved = (await made.Content.ReadFromJsonAsync<AwgOutboundResponse>().ConfigureAwait(false))!;
        var stored = (await api.GetFromJsonAsync<AwgOutboundResponse>($"/api/outbounds/{saved.Id}").ConfigureAwait(false))!;
        Assert.Equal(profile, stored.Obfuscation.CpsProfile);
        Assert.Equal(outboundI1, stored.Obfuscation.I1);
        Assert.Equal(string.Empty, stored.Obfuscation.H1);
        Assert.Equal(string.Empty, stored.Obfuscation.H2);
        Assert.Equal(string.Empty, stored.Obfuscation.H3);
        Assert.Equal(string.Empty, stored.Obfuscation.H4);

        using var changed = await api.PutAsJsonAsync($"/api/outbounds/{saved.Id}", body with
        {
            Obfuscation = ConfigAnswers.Obfuscation(settings with { I1 = null }, true, "custom"),
        }).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var cleared = (await api.GetFromJsonAsync<AwgOutboundResponse>($"/api/outbounds/{saved.Id}").ConfigureAwait(false))!;
        Assert.Null(cleared.Obfuscation.CpsProfile);
        Assert.Null(cleared.Obfuscation.I1);
        Assert.Equal(settings.HeaderProtectionKey, cleared.Obfuscation.HeaderProtectionKey);
    }

    [Theory]
    [InlineData("dns", "stun")]
    [InlineData("stun", "sip")]
    [InlineData("sip", "dns")]
    public void MismatchedPresetNamesAreNotSaved(string profile, string other)
    {
        var packet = CpsProfiles.Create(profile);
        var settings = ConfigDefaults.Plain() with { I1 = packet };
        var body = ConfigAnswers.Obfuscation(settings, true, other);
        var result = ConfigAnswers.Profile(body);
        Assert.Null(result);
    }

    [Theory]
    [InlineData("stun")]
    [InlineData("sip")]
    [InlineData("dns")]
    public void ManualPacketsDoNotInheritAPreset(string profile)
    {
        var packet = CpsProfiles.Create(profile);
        var settings = ConfigDefaults.Plain() with { I1 = packet };
        var body = ConfigAnswers.Obfuscation(settings, true, profile);
        var imported = body with { CpsProfile = null };
        var replaced = body with { I1 = "<r 16>" };
        var chain = body with { I2 = "<r 16>" };
        var manual = body with { CpsProfile = "custom" };
        var unmarked = ConfigAnswers.Profile(imported);
        var edited = ConfigAnswers.Profile(replaced);
        var extended = ConfigAnswers.Profile(chain);
        var custom = ConfigAnswers.Profile(manual);

        Assert.Null(unmarked);
        Assert.Null(edited);
        Assert.Null(extended);
        Assert.Equal("custom", custom);
    }

    [Fact]
    public void MissingProfilePreservesThePendingDraftRevision()
    {
        var config = ConfigDefaults.Fresh("awg829") with
        {
            CreatedUtc = default,
            UpdatedUtc = default,
            CpsProfile = null,
        };
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(ServerConfig))
            {
                foreach (var property in info.Properties.Where(one => one.Name is "CpsProfile" or "Ipv6AutoAddress").ToArray())
                {
                    info.Properties.Remove(property);
                }
            }
        });
        var legacy = JsonSerializer.SerializeToUtf8Bytes(config, new JsonSerializerOptions { TypeInfoResolver = resolver });
        var expected = "v2:" + Convert.ToHexStringLower(SHA256.HashData(legacy));

        Assert.Equal(expected, ConfigDraftStore.Revision(config));
        Assert.NotEqual(expected, ConfigDraftStore.Revision(config with { CpsProfile = QuicSignature.Profile }));
    }

    [Fact]
    public async Task ProfileMigrationPreservesLegacySignaturesInBothTables()
    {
        using var bench = new Bench();
        var fresh = ConfigDefaults.Fresh("awg829");
        var manual = fresh.Obfuscation with { I1 = "<b 0xaa>", I4 = "<r 12>" };
        var config = await bench.Configs.AddAsync(fresh with { IsEnabled = false, Obfuscation = manual, CpsProfile = null }, default)
            .ConfigureAwait(false);
        Assert.True(config.IsOk, config.Message);

        var route = AwgOutboundDefaults.Fresh("awgout829") with
        {
            IsEnabled = false,
            Host = "vpn.example",
            PeerKey = fresh.PublicKey,
            Address = ["10.83.0.2/32"],
            Obfuscation = manual,
        };
        var outbound = await bench.Outbounds.AddAsync(route, default).ConfigureAwait(false);
        Assert.True(outbound.IsOk, outbound.Message);
        var migrator = bench.Db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261203123000_TemplateRoutingDns").ConfigureAwait(false);
        await bench.Db.Database.ExecuteSqlRawAsync("UPDATE Configs SET I2 = '<r 17>'; UPDATE AwgOutbounds SET I2 = '<r 17>';")
            .ConfigureAwait(false);
        await migrator.MigrateAsync().ConfigureAwait(false);
        bench.Db.ChangeTracker.Clear();

        var expected = manual with { I2 = "<r 17>" };
        var configAfter = (await bench.Configs.FindAsync(config.Record!.Id, default).ConfigureAwait(false))!;
        var outboundAfter = Assert.IsType<AwgOutboundConfig>(await bench.Outbounds.FindAsync(outbound.Record!.Id, default).ConfigureAwait(false));
        Assert.Equal(expected, configAfter.Obfuscation);
        Assert.Equal(expected, outboundAfter.Obfuscation);
        Assert.Null(configAfter.CpsProfile);
        Assert.Null(outboundAfter.CpsProfile);
    }

    private sealed record SignatureResponse(string I1);

    private static ConfigRequest Request(ServerConfig config) => new(config.Name, config.Host, config.ListenPort,
        [.. config.Address], [.. config.Dns], [.. config.AllowedIps], config.Mtu, config.Keepalive, false,
        config.Nat, false, [.. config.Blocked], config.PrivateKey, config.PresharedKey,
        ConfigAnswers.Obfuscation(config.Obfuscation, true, config.CpsProfile), config.OfflineAfter, WebSocket: false,
        ServicesPort: config.ListenPort, WebSocketPath: config.WebSocketPath);
}
