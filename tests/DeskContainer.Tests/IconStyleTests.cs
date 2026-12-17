using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class IconStyleTests
{
    [Theory]
    [InlineData(IconStyle.Native)]
    [InlineData(IconStyle.Relief)]
    [InlineData(IconStyle.Material)]
    public void OldAppearanceDefaultsToNativeAndStyleSurvivesUpdates(IconStyle style)
    {
        using var workspace = new TestWorkspace();
        string path = Path.Combine(workspace.Root, AppSettingsStore.FileName);
        File.WriteAllText(path, """{"appearance":{"theme":"Dark"}}""");
        var original = AppSettingsStore.LoadOrCreate(workspace.Root, out var notice);
        Assert.Null(notice);
        Assert.Equal(IconStyle.Native, original.ResolveAppearance().IconStyle);
        AppSettingsStore.Save(path, new() { Appearance = new() { IconStyle = style, Theme = GroupTheme.Dark } });
        AppSettingsStore.Update(path, current => current.WithGroupTitle(Guid.NewGuid(), "项目"));
        var saved = AppSettingsStore.LoadOrCreate(workspace.Root, out notice).ResolveAppearance();
        Assert.Null(notice);
        Assert.Equal(style, saved.IconStyle);
        Assert.Equal(GroupTheme.Dark, saved.Theme);
    }

    [Fact]
    public async Task SwitchingStyleReplacesTheCachedVisualAndRestoresNativeIcons()
    {
        using var shell = new ShellDispatcher();
        using var catalog = new GroupItemCatalog(shell);
        string path = Environment.SystemDirectory;
        async Task<DesktopItemVisual> Load(IconStyle style)
        {
            await catalog.RefreshAtPixelSize([path], false, 48, false, style);
            return Assert.IsType<DesktopItemVisual>(catalog.Find(path));
        }

        var native = await Load(IconStyle.Native);
        Assert.Null(native.ReliefPixels);
        var relief = await Load(IconStyle.Relief);
        Assert.True(native.IsClosed);
        Assert.Same(relief, await Load(IconStyle.Relief));
        var soft = Assert.IsType<byte[]>(relief.ReliefPixels);
        var material = await Load(IconStyle.Material);
        Assert.True(relief.IsClosed);
        var strong = Assert.IsType<byte[]>(material.ReliefPixels);
        Assert.False(soft.AsSpan().SequenceEqual(strong));
        Assert.Null((await Load(IconStyle.Native)).ReliefPixels);
        Assert.True(material.IsClosed);
    }

    [Theory]
    [InlineData(48, 0.53)]
    [InlineData(48, 1)]
    [InlineData(192, 0.53)]
    [InlineData(192, 1)]
    public void SmoothBlueGradientDoesNotAcquireAFoldButSharpEdgesDo(int size, double strength)
    {
        var renderer = new IconRelief(size, strength);
        int width = renderer.SourceSize;
        byte[] Paint(Func<int, int> red)
        {
            var source = new byte[width * width * 4];
            for (int i = 0; i < width * width; i++)
            {
                source[4 * i] = 230;
                source[4 * i + 1] = 100;
                source[4 * i + 2] = (byte)red(i % width - width / 2);
                source[4 * i + 3] = 255;
            }
            return renderer.Render(source);
        }

        // Only red varies. A false bevel at B - R = 90 would also change green.
        var flat = Paint(_ => 160);
        var gradient = Paint(x => 140 + Math.Clamp(x, -30, 30));
        var split = Paint(x => x < 0 ? 110 : 170);
        int side = (int)Math.Sqrt(flat.Length / 4);
        int center = 4 * (side / 2 * side + side / 2) + 1;
        int contrast = 0;
        for (int x = -8; x <= 8; x++)
        {
            int green = center + 4 * x;
            Assert.Equal(flat[green], gradient[green]);
            contrast = Math.Max(contrast, Math.Abs(flat[green] - split[green]));
        }
        Assert.True(contrast > 3);
    }

    [Theory]
    [InlineData(48)]
    [InlineData(192)]
    public void ReliefReusesBuffersWithoutLeakingPixelsAcrossIcons(int size)
    {
        var renderer = new IconRelief(size, 1);
        var input = new byte[renderer.SourceSize * renderer.SourceSize * 4];
        Array.Fill(input, (byte)255);
        var output = renderer.Render(input);
        Assert.Contains((byte)255, output);
        for (int i = 0; i < output.Length; i += 4)
        {
            byte alpha = output[i + 3];
            Assert.True(output[i] <= alpha && output[i + 1] <= alpha && output[i + 2] <= alpha);
        }
        Array.Clear(input);
        Assert.True(renderer.Render(input).AsSpan().IndexOfAnyExcept((byte)0) < 0);
    }
}
