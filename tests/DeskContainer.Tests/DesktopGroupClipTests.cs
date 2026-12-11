using System.Text.Json;
using DeskContainer.App;
using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class DesktopGroupClipTests
{
    [Fact]
    public void StartupRecoveryRestoresTheRegionSavedByAnOlderRelease()
    {
        using var workspace = new TestWorkspace();
        string record = Path.Combine(workspace.DataDirectory, "clip.json");
        using var fixture = new IconWindow();
        fixture.SetRegion(280);
        byte[]? original = WindowDrawingRegion.ReadData(fixture.Handle);
        string? before = WindowDrawingRegion.SignatureOf(original);
        var state = WindowVisibilityState.Read(fixture.Handle) ?? throw new InvalidOperationException("Fixture window has no visibility state.");
        using var clipped = WindowDrawingRegion.Create(fixture.Handle, [fixture.Hole(70)], original);
        Assert.NotNull(clipped);
        string applied = clipped.Signature()!;
        Assert.True(clipped.Apply(fixture.Handle));
        File.WriteAllText(record, JsonSerializer.Serialize(new GroupClipRecord(state, before, applied, original),
            GroupClipJsonContext.Default.GroupClipRecord));
        Assert.False(fixture.DrawsAt(75));

        Assert.True(new DesktopIconClip(record).Restore(fixture.View));
        Assert.Equal(before, WindowDrawingRegion.ReadSignature(fixture.Handle));
        Assert.True(fixture.DrawsAt(75));
        Assert.False(fixture.DrawsAt(300));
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
