using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class DesktopVisibilityRecoveryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecoveryPreservesOriginalVisibilityAndSurvivesARecordLock(bool visible)
    {
        using var workspace = new TestWorkspace();
        using var window = CreateWindow();
        if (visible) Win32.ShowWindow(window.Handle, 4);
        var state = WindowVisibilityState.Read(window.Handle) ?? throw new InvalidOperationException();
        Assert.Equal(visible, state.Visible);
        string path = Path.Combine(workspace.DataDirectory, "desktop-full-1.json");
        Assert.True(new WindowVisibilityRecovery(path).Hide(state));
        Assert.Equal(0, Win32.IsWindowVisible(window.Handle));
        Assert.Equal(visible, File.Exists(path));

        var recovery = new WindowVisibilityRecovery(path);
        if (visible)
        {
            using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Throws<IOException>(() => recovery.Restore(window.Handle));
            Assert.Equal(0, Win32.IsWindowVisible(window.Handle));
        }
        Assert.True(recovery.Restore(window.Handle));
        Assert.Equal(visible, Win32.IsWindowVisible(window.Handle) != 0);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void RecoveryDoesNotShowAReplacementWindow()
    {
        using var workspace = new TestWorkspace();
        using var original = CreateWindow();
        using var replacement = CreateWindow();
        Win32.ShowWindow(original.Handle, 4);
        var state = WindowVisibilityState.Read(original.Handle) ?? throw new InvalidOperationException();
        string path = Path.Combine(workspace.DataDirectory, "desktop-full-1.json");
        var recovery = new WindowVisibilityRecovery(path);
        Assert.True(recovery.Hide(state));
        Assert.True(recovery.Restore(replacement.Handle));
        Assert.Equal(0, Win32.IsWindowVisible(replacement.Handle));
        Assert.False(File.Exists(path));
    }

    private static NativeWindow CreateWindow() =>
        new("", 0x80000000, 0x80, new(-30000, -30000, 1, 1), 0, (_, _, _) => null, _ => { });
}
