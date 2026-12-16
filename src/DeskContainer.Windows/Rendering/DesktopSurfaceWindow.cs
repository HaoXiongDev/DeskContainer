using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Content;

namespace DeskContainer.Windows;

public sealed partial class DesktopSurfaceWindow : IDisposable
{
    private readonly NativeWindow _window;
    private readonly ContentIsland _island;
    private readonly DesktopChildSiteBridge _bridge;
    private readonly NativeWindow? _input;
    private int _siteWidth, _siteHeight;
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
                    // The site reserves an input surface even when disabled. Place a
                    // virtually transparent Win32 child above it to own native hit testing.
                    _input = new NativeWindow("", 0x40000000, 0x00080000,
                        new(0, 0, bounds.Width, bounds.Height), Handle, InputMessage, reportFailure);
                    if (SetLayeredWindowAttributes(_input.Handle, 0, 1, 2) == 0)
                    {
                        _input.Dispose();
                        throw new Win32Exception(Marshal.GetLastPInvokeError());
                    }
                    ResizeInput();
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
            if (message == 0x0005 && _input is not null) ResizeInput(); // WM_SIZE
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

    private void ResizeInput()
    {
        if (_input is not null && Win32.GetClientRect(Handle, out var bounds) != 0)
            Win32.SetWindowPos(_input.Handle, 0, 0, 0, bounds.Width, bounds.Height, 0x50);
    }

    private nint? InputMessage(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x000F: // WM_PAINT
                if (_input is null) return null;
                nint dc = Win32.BeginPaint(_input.Handle, out var paint);
                Win32.FillRect(dc, in paint.Rectangle, GetStockObject(4));
                Win32.EndPaint(_input.Handle, in paint);
                return 0;
            case 0x0007: // WM_SETFOCUS
                SetFocus(Handle);
                return 0;
            case 0x0200:
                if (_input is not null) Win32.TrackMouseLeave(_input.Handle);
                goto case 0x02A3;
            case 0x02A3:
            case 0x0084:
            case 0x0021:
            case >= 0x0201 and <= 0x020E:
            case 0x0245 or 0x0246 or 0x0247 or 0x024C:
                return Win32.SendMessage(Handle, message, wp, lp);
            default:
                return null;
        }
    }

    public async Task WhenRendered()
    {
        var controller = DesktopRendering.Context.Controller;
        controller.Commit();
        await controller.EnsurePreviousCommitCompletedAsync();
    }

    public bool PlaceAbove(nint below) => _window.PlaceAbove(below);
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

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);
    [LibraryImport("user32.dll")] private static partial nint SetFocus(nint window);
    [LibraryImport("gdi32.dll")] private static partial nint GetStockObject(int objectId);
}
