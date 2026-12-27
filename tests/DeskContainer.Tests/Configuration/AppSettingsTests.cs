using System.Text.Json;
using DeskContainer.App;
using DeskContainer.Core;
using Xunit;

namespace DeskContainer.Tests;

public sealed class AppSettingsTests
{
    [Theory]
    [InlineData(null, "zh-CN", "zh-Hans")]
    [InlineData(null, "zh-SG", "zh-Hans")]
    [InlineData(null, "zh-Hant-HK", "zh-Hant")]
    [InlineData(null, "zh-HK", "zh-Hant")]
    [InlineData(null, "zh-MO", "zh-Hant")]
    [InlineData(null, "zh-TW", "zh-Hant")]
    [InlineData(null, "en-GB", "en-US")]
    [InlineData(null, "ja-JP", "en-US")]
    [InlineData("zh-Hant", "fr-FR", "zh-Hant")]
    [InlineData("en-US", "zh-CN", "en-US")]
    [InlineData("zh-Hans", "zh-TW", "zh-Hans")]
    [InlineData("unknown", "zh-TW", "zh-Hant")]
    public void LanguageUsesPreferenceThenWindowsDisplayLanguageThenEnglish(
        string? preference, string systemLanguage, string expected)
    {
        Assert.Equal(expected, SettingsLanguages.Resolve(preference, systemLanguage));
    }

    [Fact]
    public void LegacySettingsFollowWindowsAndRenamingPreservesLanguage()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        File.WriteAllText(path, "{}");
        Assert.Null(AppSettingsStore.LoadOrCreate(workspace.Root, out var notice).SettingsLanguage);
        Assert.Null(notice);

        AppSettingsStore.Update(path, _ => new AppSettings { SettingsLanguage = "zh-Hant" });
        Assert.Throws<IOException>(() => AppSettingsStore.Update(path, _ => throw new IOException()));
        AppSettingsStore.Update(path, current => current.WithGroupTitle(Guid.NewGuid(), "Work"));
        Assert.Equal("zh-Hant", AppSettingsStore.LoadOrCreate(workspace.Root, out notice).SettingsLanguage);
        Assert.Null(notice);
    }

    [Theory]
    [InlineData(null, IslandMaterial.Acrylic)]
    [InlineData("Acrylic", IslandMaterial.Acrylic)]
    [InlineData("Mica", IslandMaterial.Mica)]
    [InlineData("Unknown", IslandMaterial.Acrylic)]
    public void LegacyIslandMaterialNeverEnablesClipboardMonitoring(string? value, IslandMaterial expected)
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, "island.material");
        if (value is not null) File.WriteAllText(path, value);
        var settings = IslandSettings.FromLegacyFile(path);
        Assert.False(settings.Enabled);
        Assert.Equal(expected, settings.Material);
    }

    [Fact]
    public void IslandPreferencesSurviveOtherEditsAndFailedWrites()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        File.WriteAllText(path, """{ "launchAtSignIn": true, "groupSnap": { "gapDip": 9 } }""");
        var island = new IslandSettings { Enabled = true, Material = IslandMaterial.Mica };
        AppSettingsStore.Update(path, current => new AppSettings(current) { Island = island });
        AppSettingsStore.Update(path, current => new AppSettings(current) { SettingsLanguage = "en-US" });
        AppSettingsStore.Update(path, current => current.WithGroupTitle(Guid.NewGuid(), "Work"));

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Record.Exception(() => AppSettingsStore.Update(path,
                current => new AppSettings(current) { Island = new() }));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        var loaded = AppSettingsStore.LoadOrCreate(workspace.Root, out var notice);
        Assert.Null(notice);
        Assert.Equal(island, loaded.ResolveIsland());
        Assert.True(loaded.LaunchAtSignIn);
        Assert.Equal(9, loaded.GroupSnap.GapDip);
        Assert.Equal("en-US", loaded.SettingsLanguage);
        Assert.Equal("Work", Assert.Single(loaded.Groups).Value.Title);
        AppSettingsStore.Update(path, current => new AppSettings(current)
        {
            Island = current.ResolveIsland() with { Enabled = false },
        });
        Assert.Equal(island with { Enabled = false }, AppSettingsStore.LoadOrCreate(workspace.Root, out _).ResolveIsland());
    }

    [Theory]
    [InlineData(0, 255)]
    [InlineData(4, 255)]
    [InlineData(60, 114)]
    [InlineData(100, 12)]
    public void TitleBarIsFivePercentagePointsLessTransparentThanTheBody(int transparency, int alpha)
    {
        Assert.Equal(alpha, GroupAppearanceSettings.GetTitleBarAlpha(transparency));
    }

    [Fact]
    public void MissingConfigurationIsCreatedWithReadableDefaults()
    {
        using var workspace = new TestWorkspace();

        var settings = AppSettingsStore.LoadOrCreate(workspace.Root, out string? notice);

        Assert.Null(notice);
        Assert.False(settings.LaunchAtSignIn);
        Assert.True(settings.GroupSnap.Enabled);
        Assert.Equal(6, settings.GroupSnap.GapDip);
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(16, document.RootElement.GetProperty("groupSnap").GetProperty("releaseDistanceDip").GetInt32());
        Assert.Equal("Square", document.RootElement.GetProperty("newGroup").GetProperty("cornerStyle").GetString());
        Assert.False(document.RootElement.GetProperty("newGroup").TryGetProperty("moveShortcutsOnDrop", out _));
        Assert.False(document.RootElement.TryGetProperty("dock", out _));
    }

    [Fact]
    public void SavingLegacySettingsDropsRetiredSectionAndPreservesDesktopPreferences()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        File.WriteAllText(path, """
            {
              "dynamicIsland": { "enabled": true, "material": "DarkAcrylic" },
              "enableCollapse": false,
              "groupSnap": { "gapDip": 12 }
            }
            """);

        var settings = AppSettingsStore.LoadOrCreate(workspace.Root, out string? notice);
        Assert.Null(notice);
        Assert.False(settings.EnableCollapse);
        Assert.False(settings.ResolveIsland().Enabled);
        Assert.Equal(12, settings.GroupSnap.GapDip);

        AppSettingsStore.Update(path, current => current);
        using var saved = JsonDocument.Parse(File.ReadAllText(path));
        Assert.False(saved.RootElement.TryGetProperty("dynamicIsland", out _));
        Assert.False(saved.RootElement.GetProperty("enableCollapse").GetBoolean());
        Assert.Equal(12, saved.RootElement.GetProperty("groupSnap").GetProperty("gapDip").GetInt32());
    }

    [Fact]
    public void LaunchAtSignInDefaultsOffForOldFilesAndRoundTripsWhenEnabled()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        File.WriteAllText(path, """{ "groupSnap": { "gapDip": 12 } }""");

        var legacy = AppSettingsStore.LoadOrCreate(workspace.Root, out string? notice);
        Assert.Null(notice);
        Assert.False(legacy.LaunchAtSignIn);

        AppSettingsStore.Update(path, current => new AppSettings
        {
            LaunchAtSignIn = true,
            GroupSnap = current.GroupSnap,
        });
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        Assert.True(json.RootElement.GetProperty("launchAtSignIn").GetBoolean());

        var updated = AppSettingsStore.LoadOrCreate(workspace.Root, out notice);
        Assert.Null(notice);
        Assert.True(updated.LaunchAtSignIn);
        Assert.Equal(12, updated.GroupSnap.GapDip);
    }

    [Fact]
    public void FailedSaveRollsBackTheExternalStartupChange()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        AppSettingsStore.Save(path, new AppSettings());
        using var lockedConfig = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        bool registered = false;
        bool applied = false;

        var error = Record.Exception(() => AppSettingsStore.Update(path,
            _ => new AppSettings { LaunchAtSignIn = true },
            (_, updated) =>
            {
                applied = true;
                registered = updated.LaunchAtSignIn;
                return () => registered = false;
            }));

        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.True(applied);
        Assert.False(registered);
        Assert.False(AppSettingsStore.LoadOrCreate(workspace.Root, out _).LaunchAtSignIn);
    }

    [Fact]
    public void UserConfigurationAppliesToSnappingAndKeepsDefaultsForOmittedFields()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        const string json = """
            {
              "groupSnap": { "enabled": false, "gapDip": 12 },
              "newGroup": { "widthDip": 520, "cornerStyle": "Rounded", "moveShortcutsOnDrop": false }
            }
            """;
        File.WriteAllText(path, json);

        var settings = AppSettingsStore.LoadOrCreate(workspace.Root, out string? notice);

        Assert.Null(notice);
        Assert.Equal(12, settings.GroupSnap.GapDip);
        Assert.Equal(10, settings.GroupSnap.SnapDistanceDip);
        Assert.True(settings.GroupSnap.ScreenEdgeEnabled);
        Assert.True(settings.GroupSnap.KeepScreenGap);
        Assert.Equal(520, settings.NewGroup.WidthDip);
        Assert.Equal(340, settings.NewGroup.HeightDip);
        Assert.Equal(GroupCornerStyle.Rounded, settings.NewGroup.CornerStyle);
        Assert.Equal(GroupCornerStyle.Rounded, settings.ResolveAppearance().CornerStyle);
        Assert.Equal(GroupAppearanceSettings.GetCornerRadiusDip(GroupCornerStyle.Small),
            GroupAppearanceSettings.GetCornerRadiusDip(settings.ResolveAppearance().CornerStyle));
        Assert.Equal(json, File.ReadAllText(path));

        var snap = new GroupSnap([new(100, 100, 200, 180)], [new("main", new(0, 0, 1000, 800), 96, true)],
            settings.GroupSnap);
        var proposed = new LayoutRect(311, 105, 160, 140);
        Assert.Equal(proposed, snap.Apply(proposed));
    }

    [Fact]
    public void LegacyDockConfigurationKeepsGroupSettingsReadable()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        const string json = """
            {
              "dock": { "enabled": true, "autoHide": true, "items": [{ "kind": "Settings" }] },
              "groupSnap": { "gapDip": 12 },
              "appearance": { "theme": "Dark", "backgroundTransparency": 35 }
            }
            """;
        File.WriteAllText(path, json);

        var settings = AppSettingsStore.LoadOrCreate(workspace.Root, out string? notice);
        Assert.Null(notice);
        Assert.Equal(12, settings.GroupSnap.GapDip);
        Assert.Equal(GroupTheme.Dark, settings.ResolveAppearance().Theme);
        Assert.Equal(json, File.ReadAllText(path));

        AppSettingsStore.Update(path, current => current);
        using var saved = JsonDocument.Parse(File.ReadAllText(path));
        Assert.False(saved.RootElement.TryGetProperty("dock", out _));
        Assert.Equal(12, saved.RootElement.GetProperty("groupSnap").GetProperty("gapDip").GetInt32());
        Assert.Equal(35, saved.RootElement.GetProperty("appearance").GetProperty("backgroundTransparency").GetInt32());
    }

    [Fact]
    public void AppearanceAndGroupPreferencesRoundTrip()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        var id = Guid.NewGuid();
        AppSettingsStore.Save(path, new AppSettings
        {
            Appearance = new() { Theme = GroupTheme.Dark, CornerStyle = GroupCornerStyle.Rounded, BackgroundTransparency = 75 },
            Groups = { [id] = new("项目资料") },
        });
        var settings = AppSettingsStore.LoadOrCreate(workspace.Root, out var notice);
        Assert.Null(notice);
        Assert.Equal(GroupTheme.Dark, settings.ResolveAppearance().Theme);
        Assert.Equal(75, settings.ResolveAppearance().BackgroundTransparency);
        Assert.Equal(75,
            GroupAppearanceSettings.ClampBackgroundTransparency(settings.ResolveAppearance().BackgroundTransparency));
        Assert.Equal(new GroupPreferences("项目资料"), settings.Groups[id]);
    }

    [Fact]
    public void TransparencyOnlyAffectsBackgroundCoverage()
    {
        uint backdrop = PixelCompositing.Composite(0x80FF00, 0, 0xFFFFFF, 128);
        Assert.Equal(0x80408000u, backdrop);
        Assert.Equal(0xFF906030u, PixelCompositing.Composite(0x80FF00, 0x906030, 0x906030, 30));
        Assert.Equal(0x80402010u, PixelCompositing.Composite(0x80FF00, 0x402010, 0xBF9F8F, 0));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(50, 0.475)]
    [InlineData(100, 0.95)]
    public void ShadowStrengthGrowsLinearlyWithTransparency(int transparency, double expected)
    {
        Assert.Equal(expected, GroupAppearanceSettings.GetTextShadowOpacity(transparency), precision: 10);
    }

    [Fact]
    public void TextShadowIsSymmetricSoftAndScalesWithDpi()
    {
        const int width = 9;
        uint[] glyphs = new uint[width * width];
        glyphs[4 * width + 4] = 0xFFFFFF;
        byte[] horizontal = new byte[glyphs.Length];
        byte[] shadow = new byte[glyphs.Length];

        TextShadowMask.Build(glyphs, horizontal, shadow, width, width, TextShadowMask.CreateFalloff(192));
        Assert.Equal(255, Sample(4, 4));
        Assert.Equal(Sample(3, 4), Sample(5, 4));
        Assert.Equal(Sample(4, 3), Sample(4, 5));
        Assert.True(Sample(5, 4) > Sample(6, 4));
        Assert.True(Sample(6, 4) > Sample(7, 4));
        Assert.Equal(0, Sample(8, 4));

        TextShadowMask.Build(glyphs, horizontal, shadow, width, width, TextShadowMask.CreateFalloff(96));
        Assert.Equal(0, Sample(6, 4));

        byte Sample(int x, int y) => shadow[y * width + x];
    }

    [Fact]
    public void ShadowCompositesUnderContentWithThemeSpecificColor()
    {
        Assert.Equal(0xA0000000u, PixelCompositing.Composite(0, 0, 0xFFFFFF, 0, 160));
        Assert.Equal(0xA0A0A0A0u, PixelCompositing.Composite(0, 0, 0xFFFFFF, 0, 160, true));
        Assert.Equal(0xFF906030u, PixelCompositing.Composite(0, 0x906030, 0x906030, 0, 242, true));
        Assert.Equal(0, GroupAppearanceSettings.GetBackgroundAlpha(100));
    }

    [Theory]
    [InlineData("{ invalid json")]
    [InlineData("""{"groupSnap":null}""")]
    [InlineData("""{"groupSnap":{"snapDistanceDip":20,"releaseDistanceDip":10}}""")]
    [InlineData("""{"newGroup":{"cornerStyle":99}}""")]
    public void InvalidConfigurationFallsBackWithoutOverwritingTheFile(string json)
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        File.WriteAllText(path, json);

        var settings = AppSettingsStore.LoadOrCreate(workspace.Root, out string? notice);

        Assert.NotNull(notice);
        Assert.Equal(10, settings.GroupSnap.SnapDistanceDip);
        Assert.Equal(GroupCornerStyle.Square, settings.NewGroup.CornerStyle);
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public void SaveReplacesTheConfigurationOnlyAfterSuccessfulValidation()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        AppSettingsStore.LoadOrCreate(workspace.Root, out _);
        var invalid = new AppSettings { GroupSnap = new GroupSnapSettings { ReleaseDistanceDip = 1 } };
        string original = File.ReadAllText(path);
        Assert.Throws<InvalidDataException>(() => AppSettingsStore.Save(path, invalid));
        Assert.Equal(original, File.ReadAllText(path));

        var settings = new AppSettings
        {
            GroupSnap = new GroupSnapSettings { GlowEnabled = false, ScreenEdgeEnabled = false, KeepScreenGap = false },
            NewGroup = new NewGroupSettings { CornerStyle = GroupCornerStyle.Small },
        };
        AppSettingsStore.Save(path, settings);

        var actual = AppSettingsStore.LoadOrCreate(workspace.Root, out string? notice);
        Assert.Null(notice);
        Assert.False(actual.GroupSnap.GlowEnabled);
        Assert.False(actual.GroupSnap.ScreenEdgeEnabled);
        Assert.False(actual.GroupSnap.KeepScreenGap);
        Assert.Equal(GroupCornerStyle.Small, actual.NewGroup.CornerStyle);
    }

    [Fact]
    public void ReadGroupsPreservesMembersWhenPresentAndDefaultsEmptyWhenOmitted()
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, "layout.json");
        var withMembers = Guid.NewGuid();
        var withoutMembers = Guid.NewGuid();
        File.WriteAllText(path, $$"""
            {
              "schemaVersion": 3,
              "groups": [
                { "id": "{{withMembers}}", "title": "工作区", "members": ["a.txt", " ", "b.docx"] },
                { "id": "{{withoutMembers}}", "title": "其他" }
              ]
            }
            """);

        var groups = AppSettingsStore.ReadGroups(path);

        Assert.Equal(2, groups.Count);
        Assert.Equal(["a.txt", "b.docx"], groups[0].Members);
        Assert.Empty(groups[1].Members);
    }
}
