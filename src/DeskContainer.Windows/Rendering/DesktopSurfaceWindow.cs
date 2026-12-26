using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Content;

namespace DeskContainer.Windows;

public sealed partial class DesktopSurfaceWindow : IDisposable
{
    private readonly NativeWindow _window;
    private readonly ContentIsland _island;
    private readonly DesktopChildSiteBridge _bridge;
    private readonly SurfaceInputWindow? _input;
    private int _siteWidth, _siteHeight;
    internal ICompositionSupportsSystemBackdrop BackdropTarget => _island;
    public ContainerVisual Surface { get; }
    public System.Numerics.Vector2 ContentSize => _island.ActualSize;
    public nint Handle => _window.Handle;
    public Microsoft.UI.Dispatching.DispatcherQueue Dispatcher => _bridge.DispatcherQueue;

    public DesktopSurfaceWindow(string title, uint extendedStyle, Win32.Rect bounds, nint owner,
        Func<uint, nuint, nint, nint?> procedure, Action<Exception> reportFailure)
    {
        var context = DesktopRendering.Context;
        const uint popup = 0x80000000, noRedirectionBitmap = 0x00200000;
        _window = new NativeWindow(title, popup, extendedStyle | noRedirectionBitmap, bounds, owner, HostMessage, reportFailure);
        Surface = context.Compositor.CreateContainerVisual();
        Surface.RelativeSizeAdjustment = new(1, 1);
        Surface.IsHitTestVisible = false;
        _island = ContentIsland.Create(Surface);
        _island.IsHitTestVisibleWhenTransparent = false;
        try
        {
            _bridge = DesktopChildSiteBridge.Create(context.Compositor, Win32Interop.GetWindowIdFromWindow(Handle));
            try
            {
                _bridge.Connect(_island);
                _bridge.OverrideScale = 1;
                _bridge.ResizePolicy = ContentSizePolicy.ResizeContentToParentWindow;
                _bridge.Show();
                // The parent owns all mouse, keyboard, and OLE drag/drop input.
                _bridge.Disable();
                if ((extendedStyle & 0x20) == 0)
                {
                    _input = new SurfaceInputWindow(Handle, reportFailure);
                }
            }
            catch
            {
                _bridge.Dispose();
                throw;
            }
        }
        catch
        {
            _island.Dispose();
            Surface.Dispose();
            _window.Dispose();
            throw;
        }

        nint? HostMessage(uint message, nuint wp, nint lp)
        {
            // Windows can rescale the child site independently of the host on a display change.
            if (message is 0x007E or 0x02E0) _siteWidth = _siteHeight = 0;
            if (message == 0x0005 && _input is not null) _input.Resize(); // WM_SIZE
            return procedure(message, wp, lp);
        }
    }

    // The parent clips the site. Reserve space on the composition child only, so
    // changing the parent bounds never scales the previous frame to fill them.
    public void EnsureCompositionSize(int width, int height)
    {
        if (width <= _siteWidth && height <= _siteHeight) return;
        if (_siteWidth == 0) _bridge.ResizePolicy = ContentSizePolicy.None;
        const int reserve = 128;
        int nextWidth = width > _siteWidth ? width + reserve : _siteWidth;
        int nextHeight = height > _siteHeight ? height + reserve : _siteHeight;
        _bridge.MoveAndResize(new(0, 0, nextWidth, nextHeight));
        _siteWidth = nextWidth;
        _siteHeight = nextHeight;
    }

    public async Task WhenRendered()
    {
        var controller = DesktopRendering.Context.Controller;
        controller.Commit();
        await controller.EnsurePreviousCommitCompletedAsync();
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static partial int SetWindowLong(nint window, int index, int value);

    [System.Runtime.InteropServices.LibraryImport("user32.dll", SetLastError = true)]
    private static partial int SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);

    public void SetPassThrough(bool passive)
    {
        const int extended = -20, transparent = 0x20;
        int style = Win32.GetWindowLong(Handle, extended);
        if (passive == ((style & transparent) != 0)) return;
        if (passive && _input != null) Win32.ShowWindow(_input.Handle, 0);
        // WS_EX_TRANSPARENT alone only affects paint order across ordinary HWNDs.
        const int layered = 0x80000;
        int target = passive ? style | transparent : style & ~transparent;
        if (SetWindowLong(Handle, extended, target | layered) == 0 ||
            ((style & layered) == 0 && SetLayeredWindowAttributes(Handle, 0, 255, 2) == 0))
            throw new InvalidOperationException("无法切换浮窗的鼠标穿透状态。");
        if (!passive) _input?.Resize();
    }

    public bool PlaceAbove(nint below) => _window.PlaceAbove(below);
    public bool TrackMouseLeave() => Win32.TrackMouseLeave(_input?.Handle ?? Handle);
    public bool IsInputAt(Win32.Point point)
    {
        nint hit = Win32.WindowFromPoint(point);
        return hit == Handle || _input?.Handle == hit;
    }

    public void Dispose()
    {
        _input?.Dispose();
        _bridge.Dispose();
        _island.Dispose();
        Surface.Dispose();
        _window.Dispose();
    }
}
