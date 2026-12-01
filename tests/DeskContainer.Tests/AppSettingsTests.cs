using System.Text.Json;
using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class AppSettingsTests
{
    [Fact]
    public void MissingConfigurationIsCreatedWithReadableDefaults()
    {
        using var workspace = new TestWorkspace();

        var settings = AppSettingsStore.LoadOrCreate(workspace.Root, out string? notice);

        Assert.Null(notice);
        Assert.True(settings.GroupSnap.Enabled);
        Assert.Equal(6, settings.GroupSnap.GapDip);
        Assert.True(settings.NewGroup.MoveShortcutsOnDrop);
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(16, document.RootElement.GetProperty("groupSnap").GetProperty("releaseDistanceDip").GetInt32());
        Assert.Equal("Square", document.RootElement.GetProperty("newGroup").GetProperty("cornerStyle").GetString());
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
        Assert.Equal(520, settings.NewGroup.WidthDip);
        Assert.Equal(340, settings.NewGroup.HeightDip);
        Assert.Equal(GroupCornerStyle.Rounded, settings.NewGroup.CornerStyle);
        Assert.False(settings.NewGroup.MoveShortcutsOnDrop);
        Assert.Equal(json, File.ReadAllText(path));

        var snap = new GroupSnap([new(100, 100, 200, 180)], [new("main", new(0, 0, 1000, 800), 96, true)],
            settings.GroupSnap);
        var proposed = new Win32.Rect(311, 105, 160, 140);
        Assert.Equal(proposed, snap.Apply(proposed));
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
}
