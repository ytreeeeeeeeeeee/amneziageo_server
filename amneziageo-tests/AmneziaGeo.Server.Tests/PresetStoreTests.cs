using AmneziaGeo.Server.Api.Clients;
using AmneziaGeo.Server.Awg.Client;
using AmneziaGeo.Server.Dal;
using AmneziaGeo.Server.Routing.Template;

namespace AmneziaGeo.Server.Tests;

public class PresetStoreTests
{
    [Fact]
    public async Task APresetReadsBackAsItWasWritten()
    {
        using var bench = new Bench();

        var added = await bench.Presets.AddAsync(
            Fresh("blocked") with { Direct = ["geoip:RU"], Block = ["https://ads.example.com/x"], AllUdp = true, Full = true },
            CancellationToken.None);
        var read = await bench.Presets.FindAsync(added.Record!.Id, CancellationToken.None);

        Assert.True(added.IsOk, added.Message);
        Assert.Equal("blocked", read!.Name);
        Assert.Equal(["geosite:youtube", "cidr:10.0.0.0/8"], read.Proxy);
        Assert.Equal(["geoip:ru"], read.Direct);
        Assert.Equal(["domain:ads.example.com"], read.Block);
        Assert.True(read.AllUdp);
        Assert.True(read.Full);
    }

    [Fact]
    public async Task TwoPresetsUnderOneNameAreRefused()
    {
        using var bench = new Bench();

        await bench.Presets.AddAsync(Fresh("blocked"), CancellationToken.None);
        var second = await bench.Presets.AddAsync(Fresh(" blocked "), CancellationToken.None);

        Assert.Equal(PresetOutcome.NameTaken, second.Outcome);
        Assert.Equal("name-taken", second.Code);
    }

    [Fact]
    public async Task AnApplicationReadsBackWholeWithItsSpaces()
    {
        using var bench = new Bench();

        var added = await bench.Presets.AddAsync(
            Fresh("apps") with
            {
                Proxy = ["app:Telegram Desktop", " APP:PATH = C:\\Program Files\\Telegram\\Telegram.exe ", "app:pkg=org.telegram.messenger"],
                Direct = ["app:Discord", "geoip:ru"],
            },
            CancellationToken.None);
        var read = await bench.Presets.FindAsync(added.Record!.Id, CancellationToken.None);

        Assert.True(added.IsOk, added.Message);
        Assert.Equal(["app:Telegram Desktop", "app:path=C:\\Program Files\\Telegram\\Telegram.exe", "app:pkg=org.telegram.messenger"], read!.Proxy);
        Assert.Equal(["app:Discord", "geoip:ru"], read.Direct);
        Assert.Equal(["proxy|app:Telegram Desktop", "proxy|app:path=C:\\Program Files\\Telegram\\Telegram.exe", "proxy|app:pkg=org.telegram.messenger", "direct|app:Discord", "direct|geoip:ru"], PresetRules.Rules(read));
    }

    [Fact]
    public async Task AFullPresetKeepsAllApplicationExceptions()
    {
        using var bench = new Bench();
        var packages = Enumerable.Range(0, 827).Select(index => $"app:pkg=org.example.app{index}").ToArray();
        var added = await bench.Presets.AddAsync(
            Fresh("android") with { Proxy = [], Direct = packages, Full = true, IsDefault = true, ReadOnly = true },
            CancellationToken.None);

        Assert.True(added.IsOk, added.Message);
        var read = await bench.Presets.FindAsync(added.Record!.Id, CancellationToken.None);
        Assert.Equal(packages.Select(package => $"direct|{package}"), PresetRules.Rules(read!));
        Assert.True(read!.Full && read.IsDefault && read.ReadOnly);
    }

    [Theory]
    [InlineData(1024, 0, 0, true)]
    [InlineData(0, 1024, 0, true)]
    [InlineData(0, 0, 1024, true)]
    [InlineData(341, 341, 342, true)]
    [InlineData(341, 341, 343, false)]
    public void APresetFitsTheClientLimitAcrossAllBuckets(int proxyCount, int directCount, int blockCount, bool fits)
    {
        var preset = Fresh("android") with
        {
            Proxy = Enumerable.Range(0, proxyCount).Select(index => $"domain:proxy{index}.example.com").ToArray(),
            Direct = Enumerable.Range(0, directCount).Select(index => $"app:pkg=org.example.app{index}").ToArray(),
            Block = Enumerable.Range(0, blockCount).Select(index => $"domain:ads{index}.example.com").ToArray(),
        };

        Assert.Equal(fits ? null : "too-many-preset-entries", PresetRules.Check(preset)?.Code);
    }

    [Fact]
    public async Task TheWholePresetLimitCanBeStoredInBlock()
    {
        using var bench = new Bench();
        var entries = Enumerable.Range(0, PresetRules.MaxEntries)
            .Select(index => $"domain:ads{index}.example.com").ToArray();
        var added = await bench.Presets.AddAsync(Fresh("blocked") with { Proxy = [], Block = entries }, CancellationToken.None);

        Assert.True(added.IsOk, added.Message);
        var stored = await bench.Presets.FindAsync(added.Record!.Id, CancellationToken.None);
        Assert.Equal(entries, stored!.Block);
    }

    [Fact]
    public async Task TheBlockListTakesNoApplication()
    {
        using var bench = new Bench();

        var added = await bench.Presets.AddAsync(Fresh("apps") with { Block = ["app:Telegram"] }, CancellationToken.None);

        Assert.Equal(PresetOutcome.Invalid, added.Outcome);
        Assert.Equal("bad-entry", added.Code);
    }

    [Fact]
    public async Task ATemplateTakesNoApplication()
    {
        using var bench = new Bench();

        var added = await bench.Templates.AddAsync(Template("apps") with { Entries = ["app:Telegram"] }, CancellationToken.None);

        Assert.Equal(TemplateOutcome.Invalid, added.Outcome);
        Assert.Equal("bad-entry", added.Code);
    }

    [Fact]
    public void ARequestKeepsALineOfAnApplicationWholeAndSplitsTheOthers()
    {
        var entries = PresetAnswers.Entries(["app:Telegram Desktop", "geosite:youtube, geoip:RU", "app:Discord\napp:Slack", "geoip:ru"]);

        Assert.Equal(["app:Telegram Desktop", "geosite:youtube", "geoip:ru", "app:Discord", "app:Slack"], entries);
    }

    [Fact]
    public void ALineOfAnApplication_PartsWhereAnotherEntryFollowsACommaOrASemicolon()
    {
        var entries = PresetAnswers.Entries(
        [
            "app:Telegram, app:Zoom",
            "app:Signal, geoip:RU; domain:x.example",
            "app:Viber, 10.0.0.0/8, y.example",
            "app:Foo, Bar",
            @"app:path=C:\Program Files\A, B\b.exe",
        ]);

        Assert.Equal(
            [
                "app:Telegram",
                "app:Zoom",
                "app:Signal",
                "geoip:ru",
                "domain:x.example",
                "app:Viber",
                "cidr:10.0.0.0/8",
                "domain:y.example",
                "app:Foo, Bar",
                @"app:path=C:\Program Files\A, B\b.exe",
            ],
            entries);
    }

    [Fact]
    public void AnApplication_KeepsNoCommaNoOtherEntryFollows()
    {
        var entries = PresetAnswers.Entries(["app:Telegram, app:Zoom,", "app:Viber, , app:Skype;", "app:Signal ,"]);

        Assert.Equal(["app:Telegram", "app:Zoom", "app:Viber", "app:Skype", "app:Signal"], entries);
    }

    [Fact]
    public void AnApplicationAfterAnotherEntry_KeepsItsWholeName()
    {
        var entries = PresetAnswers.Entries(
        [
            "geoip:us, app:Discord Canary",
            "geoip:ru app:Telegram Desktop, y.example",
            "geosite:youtube; app:Zoom Workplace; geoip:de",
        ]);

        Assert.Equal(
            [
                "geoip:us",
                "app:Discord Canary",
                "geoip:ru",
                "app:Telegram Desktop",
                "domain:y.example",
                "geosite:youtube",
                "app:Zoom Workplace",
                "geoip:de",
            ],
            entries);
    }

    [Theory]
    [InlineData("keyword:ads", "bad-entry")]
    [InlineData("not an entry", "bad-entry")]
    [InlineData("app:", "bad-entry")]
    [InlineData("app:=Telegram", "bad-entry")]
    [InlineData("app:file=Telegram.exe", "bad-entry")]
    [InlineData("app:path=", "bad-entry")]
    [InlineData("app:Tele|gram", "bad-entry")]
    public async Task ABadEntryIsRefusedByCode(string entry, string code)
    {
        using var bench = new Bench();

        var added = await bench.Presets.AddAsync(Fresh("blocked") with { Block = [entry] }, CancellationToken.None);

        Assert.Equal(PresetOutcome.Invalid, added.Outcome);
        Assert.Equal(code, added.Code);
    }

    [Fact]
    public async Task APresetWithoutANameIsRefused()
    {
        using var bench = new Bench();

        var added = await bench.Presets.AddAsync(Fresh("  "), CancellationToken.None);

        Assert.Equal("bad-preset-name", added.Code);
    }

    [Fact]
    public async Task APresetATemplateNamesIsNotRemoved()
    {
        using var bench = new Bench();
        var preset = (await bench.Presets.AddAsync(Fresh("blocked"), CancellationToken.None)).Record!;
        await bench.Templates.AddAsync(Template("phones") with { Presets = [preset.Id] }, CancellationToken.None);

        var removed = await bench.Presets.RemoveAsync(preset.Id, CancellationToken.None);
        var uses = await bench.Presets.UsesAsync(CancellationToken.None);

        Assert.Equal(PresetOutcome.InUse, removed.Outcome);
        Assert.Equal("preset-in-use", removed.Code);
        Assert.Equal(1, uses[preset.Id]);
    }

    [Fact]
    public async Task AFreePresetIsRemoved()
    {
        using var bench = new Bench();
        var preset = (await bench.Presets.AddAsync(Fresh("blocked"), CancellationToken.None)).Record!;

        var removed = await bench.Presets.RemoveAsync(preset.Id, CancellationToken.None);

        Assert.True(removed.IsOk, removed.Message);
        Assert.Null(await bench.Presets.FindAsync(preset.Id, CancellationToken.None));
    }

    [Fact]
    public async Task ATemplateKeepsItsPresetsInTheirOrder()
    {
        using var bench = new Bench();
        var first = (await bench.Presets.AddAsync(Fresh("first"), CancellationToken.None)).Record!;
        var second = (await bench.Presets.AddAsync(Fresh("second"), CancellationToken.None)).Record!;

        var added = await bench.Templates.AddAsync(
            Template("phones") with { Presets = [second.Id, first.Id, second.Id] },
            CancellationToken.None);
        var read = await bench.Templates.FindAsync(added.Record!.Id, CancellationToken.None);
        var handed = await bench.Presets.ListAsync(read!.Presets, CancellationToken.None);

        Assert.True(added.IsOk, added.Message);
        Assert.Equal([second.Id, first.Id], read.Presets);
        Assert.Equal(["second", "first"], handed.Select(preset => preset.Name));
    }

    [Fact]
    public async Task ATemplateNamingAPresetThePanelDoesNotHoldIsRefused()
    {
        using var bench = new Bench();

        var added = await bench.Templates.AddAsync(Template("phones") with { Presets = [42] }, CancellationToken.None);

        Assert.Equal(TemplateOutcome.Invalid, added.Outcome);
        Assert.Equal("unknown-preset", added.Code);
    }

    [Fact]
    public void TheRulesOfAPresetSayWhatEachEntryDoes()
    {
        var rules = PresetRules.Rules(Fresh("blocked") with { Direct = ["geoip:ru"], Block = ["domain:ads.example.com"] });

        Assert.Equal(
            ["proxy|geosite:youtube", "proxy|10.0.0.0/8", "direct|geoip:ru", "block|domain:ads.example.com"],
            rules);
    }

    [Fact]
    public async Task ACommandOnAPresetThePanelDoesNotHoldIsRefused()
    {
        using var bench = new Bench();

        var changed = await bench.Presets.ChangeAsync(9, Fresh("blocked"), CancellationToken.None);
        var removed = await bench.Presets.RemoveAsync(9, CancellationToken.None);

        Assert.Equal(PresetOutcome.Unknown, changed.Outcome);
        Assert.Equal(PresetOutcome.Unknown, removed.Outcome);
    }

    [Fact]
    public async Task EveryPresetIsGivenAnIdentifierOfItsOwn()
    {
        using var bench = new Bench();

        var first = (await bench.Presets.AddAsync(Fresh("first"), CancellationToken.None)).Record!;
        var second = (await bench.Presets.AddAsync(Fresh("second") with { Uid = first.Uid }, CancellationToken.None)).Record!;

        Assert.True(Guid.TryParseExact(first.Uid, "D", out _), first.Uid);
        Assert.True(Guid.TryParseExact(second.Uid, "D", out _), second.Uid);
        Assert.NotEqual(first.Uid, second.Uid);
    }

    [Fact]
    public async Task AChangeKeepsTheIdentifierOfAPreset()
    {
        using var bench = new Bench();
        var added = (await bench.Presets.AddAsync(Fresh("blocked"), CancellationToken.None)).Record!;

        var changed = await bench.Presets.ChangeAsync(
            added.Id,
            Fresh("renamed") with { Uid = "another", Direct = ["geoip:ru"] },
            CancellationToken.None);
        var read = await bench.Presets.FindAsync(added.Id, CancellationToken.None);

        Assert.True(changed.IsOk, changed.Message);
        Assert.Equal(added.Uid, changed.Record!.Uid);
        Assert.Equal(added.Uid, read!.Uid);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("proxy")]
    [InlineData("direct")]
    [InlineData("block")]
    [InlineData("udp")]
    [InlineData("full")]
    public async Task AChangeOfTheListMovesItsTime(string what)
    {
        using var bench = new Bench();
        var added = (await bench.Presets.AddAsync(Fresh("blocked"), CancellationToken.None)).Record!;
        bench.Clock.Pass(TimeSpan.FromHours(1));

        var changed = await bench.Presets.ChangeAsync(added.Id, Changed(what), CancellationToken.None);

        Assert.True(changed.IsOk, changed.Message);
        Assert.Equal(added.UpdatedUtc + TimeSpan.FromHours(1), changed.Record!.UpdatedUtc);
    }

    [Fact]
    public async Task AChangeThatLeavesTheListAsItWasKeepsItsTime()
    {
        using var bench = new Bench();
        var added = (await bench.Presets.AddAsync(Fresh("blocked"), CancellationToken.None)).Record!;
        bench.Clock.Pass(TimeSpan.FromHours(1));

        var saved = (await bench.Presets.ChangeAsync(added.Id, Fresh("blocked"), CancellationToken.None)).Record!;
        var flagged = (await bench.Presets.ChangeAsync(added.Id, Fresh("blocked") with { IsDefault = true }, CancellationToken.None)).Record!;
        var read = await bench.Presets.FindAsync(added.Id, CancellationToken.None);

        Assert.Equal(added.UpdatedUtc, saved.UpdatedUtc);
        Assert.Equal(added.UpdatedUtc, flagged.UpdatedUtc);
        Assert.False(added.IsDefault);
        Assert.True(read!.IsDefault);
    }

    [Fact]
    public void ARequestCarriesTheDefaultFlagAndTheAnswerTheIdentifier()
    {
        var draft = PresetAnswers.Draft(new PresetRequest("blocked", ["geosite:youtube"], null, null, IsDefault: true));
        var answer = PresetAnswers.Preset(draft with { Id = 7, Uid = "0f8fad5b-d9cb-469f-a165-70867728950e" }, [3, 4]);

        Assert.True(draft.IsDefault);
        Assert.False(PresetAnswers.Draft(new PresetRequest("blocked", null, null, null)).IsDefault);
        Assert.True(PresetAnswers.Draft(new PresetRequest("blocked", null, null, null), draft).IsDefault);
        Assert.False(PresetAnswers.Draft(new PresetRequest("blocked", null, null, null, IsDefault: false), draft).IsDefault);
        Assert.True(answer.IsDefault);
        Assert.Equal("0f8fad5b-d9cb-469f-a165-70867728950e", answer.Uid);
    }

    [Fact]
    public async Task TheReadOnlyMarkReadsBackAndLeavesTheTimeOfTheList()
    {
        using var bench = new Bench();
        var added = (await bench.Presets.AddAsync(Fresh("blocked") with { ReadOnly = true }, CancellationToken.None)).Record!;
        bench.Clock.Pass(TimeSpan.FromHours(1));

        var freed = (await bench.Presets.ChangeAsync(added.Id, Fresh("blocked"), CancellationToken.None)).Record!;
        var read = await bench.Presets.FindAsync(added.Id, CancellationToken.None);

        Assert.True(added.ReadOnly);
        Assert.False(freed.ReadOnly);
        Assert.False(read!.ReadOnly);
        Assert.Equal(added.UpdatedUtc, freed.UpdatedUtc);
    }

    [Fact]
    public void ARequestThatLeavesTheReadOnlyMarkOutKeepsTheOneHeld()
    {
        var draft = PresetAnswers.Draft(new PresetRequest("blocked", ["geosite:youtube"], null, null, ReadOnly: true));
        var answer = PresetAnswers.Preset(draft with { Id = 7 }, []);

        Assert.True(draft.ReadOnly);
        Assert.True(answer.ReadOnly);
        Assert.False(PresetAnswers.Draft(new PresetRequest("blocked", null, null, null)).ReadOnly);
        Assert.True(PresetAnswers.Draft(new PresetRequest("blocked", null, null, null), draft).ReadOnly);
        Assert.False(PresetAnswers.Draft(new PresetRequest("blocked", null, null, null, ReadOnly: false), draft).ReadOnly);
    }

    [Fact]
    public async Task ANewPresetThatTunnelsEverything_IsTaken()
    {
        using var bench = new Bench();

        var added = await bench.Presets.AddAsync(Fresh("all") with { Full = true }, CancellationToken.None);

        Assert.True(added.IsOk, added.Message);
        Assert.True(added.Record!.Full);
    }

    [Fact]
    public async Task APreset_IsTurnedToTunnelEverythingAndBack()
    {
        using var bench = new Bench();
        var added = (await bench.Presets.AddAsync(Fresh("blocked"), CancellationToken.None)).Record!;

        var turned = await bench.Presets.ChangeAsync(added.Id, Fresh("blocked") with { Full = true }, CancellationToken.None);
        var back = await bench.Presets.ChangeAsync(added.Id, Fresh("blocked"), CancellationToken.None);

        Assert.True(turned.IsOk, turned.Message);
        Assert.True(turned.Record!.Full);
        Assert.True(back.IsOk, back.Message);
        Assert.False(back.Record!.Full);
    }

    private static RoutingPreset Changed(string what) => what switch
    {
        "name" => Fresh("renamed"),
        "proxy" => Fresh("blocked") with { Proxy = ["geosite:youtube"] },
        "direct" => Fresh("blocked") with { Direct = ["geoip:ru"] },
        "block" => Fresh("blocked") with { Block = ["domain:ads.example.com"] },
        "udp" => Fresh("blocked") with { AllUdp = true },
        _ => Fresh("blocked") with { Full = true },
    };

    private static RoutingPreset Fresh(string name) => new()
    {
        Name = name,
        Proxy = ["geosite:youtube", "10.0.0.0/8"],
    };

    private static ClientTemplate Template(string name) => new()
    {
        Name = name,
        AllowedIps = ["0.0.0.0/0"],
    };
}
