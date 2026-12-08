using DeskContainer.App;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class DesktopGroupClipTests
{
    [Fact]
    public void StartupRecoveryRestoresTheOriginalCustomRegionAfterMultipleUpdates()
    {
        using var workspace = new TestWorkspace();
        string record = Path.Combine(workspace.DataDirectory, "clip.json");
        using var fixture = new IconWindow();
        fixture.SetRegion(280);
        string? original = WindowDrawingRegion.ReadSignature(fixture.Handle);
        var clip = new DesktopGroupClip(record);

        Assert.True(clip.Update(fixture.View, [fixture.Hole(30)]));
        Assert.False(fixture.DrawsAt(35));
        Assert.True(fixture.DrawsAt(75));
        Assert.False(fixture.DrawsAt(300));

        Assert.True(clip.Update(fixture.View, [fixture.Hole(70)]));
        Assert.True(fixture.DrawsAt(35));
        Assert.False(fixture.DrawsAt(75));
        Assert.False(fixture.DrawsAt(300));

        Assert.True(new DesktopGroupClip(record).Restore(fixture.View));
        Assert.Equal(original, WindowDrawingRegion.ReadSignature(fixture.Handle));
        Assert.False(File.Exists(record));
    }

    [Fact]
    public void RemovingTheLastHoleRestoresTheLatestRegionFromAnotherOwner()
    {
        using var workspace = new TestWorkspace();
        string record = Path.Combine(workspace.DataDirectory, "clip.json");
        using var fixture = new IconWindow();
        fixture.SetRegion(280);
        var clip = new DesktopGroupClip(record);
        Assert.True(clip.Update(fixture.View, [fixture.Hole(30)]));

        fixture.SetRegion(250);
        string? replacement = WindowDrawingRegion.ReadSignature(fixture.Handle);
        Assert.True(clip.Update(fixture.View, [fixture.Hole(70)]));
        Assert.False(fixture.DrawsAt(75));
        Assert.False(fixture.DrawsAt(260));

        Assert.True(clip.Update(fixture.View, []));
        Assert.Equal(replacement, WindowDrawingRegion.ReadSignature(fixture.Handle));
        Assert.False(File.Exists(record));
    }

    private sealed class IconWindow : IDisposable
    {
        private readonly nint _previousDpi = Win32.SetThreadDpiAwarenessContext((nint)(-4));

        public nint Handle { get; } = Win32.CreateWindowEx(0, "STATIC", "", 0x80000000,
            0, 0, 360, 180, 0, 0, Win32.GetModuleHandle(null), 0);

        public DesktopIconViewState View
        {
            get
            {
                var state = WindowVisibilityState.Read(Handle) ?? throw new InvalidOperationException("The fixture window is unavailable.");
                return new(state.SessionId, state.ProcessId, state.ProcessStartTimeUtc, Handle, Handle, state.Visible, state.Visible);
            }
        }

        public Win32.Rect Hole(int x) => new(x, 20, 20, 20);

        public void SetRegion(int width)
        {
            nint region = Win32.CreateRectRgn(0, 0, width, 170);
            Assert.NotEqual(0, region);
            if (Win32.SetWindowRgn(Handle, region, 0) != 0) return;
            Win32.DeleteObject(region);
            throw new InvalidOperationException("The fixture region could not be applied.");
        }

        public bool DrawsAt(int x)
        {
            nint region = Win32.CreateRectRgn(0, 0, 0, 0);
            Assert.NotEqual(0, region);
            try
            {
                Assert.NotEqual(0, Win32.GetWindowRgn(Handle, region));
                return Win32.PtInRegion(region, x, 30) != 0;
            }
            finally { Win32.DeleteObject(region); }
        }

        public void Dispose()
        {
            Win32.DestroyWindow(Handle);
            if (_previousDpi != 0) Win32.SetThreadDpiAwarenessContext(_previousDpi);
        }
    }
}
