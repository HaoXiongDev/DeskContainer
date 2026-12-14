using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Content;

namespace DeskContainer.Windows.DynamicIsland;

public sealed partial class IslandSurfaceHost : IDisposable
{
    private readonly NativeWindow _visualWindow;
    private readonly ContentIsland _island;
    private readonly DesktopChildSiteBridge _bridge;
    private readonly NativeWindow _interactionWindow;
    private DesktopAcrylicController? _acrylic;
    private DesktopChildSiteBridge? _glassBridge;
    private ContentIsland? _glassIsland;
    private ContainerVisual? _glassRoot;
    private Win32.Rect _glassBounds;
    private int _glassRadius;
    private Win32.Rect _visualBounds;
    private Win32.Rect _interactionBounds;
    private int _cornerRadius;
    private bool _clickThrough = true;
    private bool _interactionVisible;
    private bool _visualVisible;

    public ContainerVisual Surface { get; }
    public Compositor Compositor => Surface.Compositor;
    public nint VisualHandle => _visualWindow.Handle;
    public nint InteractionHandle => _interactionWindow.Handle;
    public bool IsClickThrough => _clickThrough;

    public IslandSurfaceHost(
        Win32.Rect initialVisualBounds,
        Func<uint, nuint, nint, nint?> interactionProcedure,
        Action<Exception> reportFailure)
    {
        var context = DesktopRendering.Context;
        const uint popup = 0x80000000;
        const uint visualEx = (uint)(
            IslandWindowInterop.WsExTopMost |
            IslandWindowInterop.WsExToolWindow |
            IslandWindowInterop.WsExNoActivate |
            IslandWindowInterop.WsExNoRedirectionBitmap |
            IslandWindowInterop.WsExLayered |
            IslandWindowInterop.WsExTransparent);

        _visualBounds = initialVisualBounds;
        _visualWindow = new NativeWindow(
            "DeskContainer.DynamicIsland.Visual",
            popup,
            visualEx,
            initialVisualBounds,
            0,
            VisualWindowProcedure,
            reportFailure);

        Surface = context.Compositor.CreateContainerVisual();
        Surface.RelativeSizeAdjustment = new(1, 1);
        Surface.IsHitTestVisible = false;
        _island = ContentIsland.Create(Surface);
        _island.IsHitTestVisibleWhenTransparent = false;

        try
        {
            _bridge = DesktopChildSiteBridge.Create(context.Compositor, Win32Interop.GetWindowIdFromWindow(VisualHandle));
            try
            {
                _bridge.Connect(_island);
                _bridge.OverrideScale = 1;
                _bridge.ResizePolicy = ContentSizePolicy.ResizeContentToParentWindow;
                _bridge.Show();
                _bridge.Disable();
            }
            catch
            {
                _bridge.Dispose();
                throw;
            }

            const uint interactionEx = (uint)(
                IslandWindowInterop.WsExTopMost |
                IslandWindowInterop.WsExToolWindow |
                IslandWindowInterop.WsExNoActivate |
                IslandWindowInterop.WsExLayered |
                IslandWindowInterop.WsExTransparent);

            _interactionBounds = new Win32.Rect(initialVisualBounds.Left, initialVisualBounds.Top, 1, 1);
            _interactionWindow = new NativeWindow(
                "DeskContainer.DynamicIsland.Input",
                popup,
                interactionEx,
                _interactionBounds,
                0,
                (msg, wp, lp) =>
                {
                    if (msg == 0x000F)
                    {
                        if (_interactionWindow is null) return null;
                        nint dc = Win32.BeginPaint(_interactionWindow.Handle, out var paint);
                        Win32.FillRect(dc, in paint.Rectangle, GetStockObject(4));
                        Win32.EndPaint(_interactionWindow.Handle, in paint);
                        return 0;
                    }

                    if (msg == 0x0014) return 1;
                    if (msg == IslandWindowInterop.WmMouseActivate) return IslandWindowInterop.MaNoActivate;
                    if (msg == 0x0007) return 0;

                    return interactionProcedure(msg, wp, lp);
                },
                reportFailure);

            if (IslandWindowInterop.SetLayeredWindowAttributes(_interactionWindow.Handle, 0, 1, 2) == 0)
            {
                _interactionWindow.Dispose();
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
        catch
        {
            _island.Dispose();
            Surface.Dispose();
            _visualWindow.Dispose();
            throw;
        }
    }

    private static nint? VisualWindowProcedure(uint message, nuint wp, nint lp) => message switch
    {
        IslandWindowInterop.WmMouseActivate => IslandWindowInterop.MaNoActivate,
        0x0084 => -1,
        _ => null,
    };

    public bool CreateAcrylicBackdrop()
    {
        if (!DesktopAcrylicController.IsSupported()) return false;
        // SystemBackdrop covers an entire ContentIsland. Give it a separate child
        // so the transparent shadow margins of the foreground remain clear.
        _glassRoot = Compositor.CreateContainerVisual();
        _glassRoot.IsHitTestVisible = false;
        _glassIsland = ContentIsland.Create(_glassRoot);
        _glassBridge = DesktopChildSiteBridge.Create(Compositor, Win32Interop.GetWindowIdFromWindow(VisualHandle));
        _glassBridge.Connect(_glassIsland);
        _glassBridge.OverrideScale = 1;
        _glassBridge.MoveInZOrderAtBottom();
        _glassBridge.Disable();
        _acrylic = new DesktopAcrylicController { TintOpacity = 0, LuminosityOpacity = 0 };
        _acrylic.SetSystemBackdropConfiguration(new SystemBackdropConfiguration { IsInputActive = true });
        return _acrylic.AddSystemBackdropTarget(_glassIsland);
    }

    public void UpdateBackdrop(Win32.Rect bounds, int radius, bool visible)
    {
        if (_glassBridge is null) return;
        if (!visible)
        {
            if (_glassBridge.IsVisible) _glassBridge.Hide();
            return;
        }

        if (!_glassBounds.Equals(bounds) || radius != _glassRadius)
        {
            _glassBridge.MoveAndResize(new(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
            SetRoundedRegion(Win32Interop.GetWindowFromWindowId(_glassBridge.WindowId), bounds, radius);
            _glassBounds = bounds;
            _glassRadius = radius;
        }

        if (!_glassBridge.IsVisible) _glassBridge.Show();
    }

    private static void SetRoundedRegion(nint window, Win32.Rect bounds, int radius)
    {
        nint region = Win32.CreateRoundRectRgn(0, 0, bounds.Width + 1, bounds.Height + 1, radius * 2, radius * 2);
        // Windows owns the region only after a successful SetWindowRgn.
        if (region != 0 && Win32.SetWindowRgn(window, region, 1) == 0) Win32.DeleteObject(region);
    }

    public void SetVisualBounds(Win32.Rect bounds, bool visible)
    {
        const uint baseFlags = 0x0010 | 0x0200;
        if (visible)
        {
            uint flags = baseFlags | (_visualVisible ? 0u : 0x0040u);
            if (!_visualVisible || !_visualBounds.Equals(bounds))
            {
                nint insertAfter = _interactionVisible && !_clickThrough
                    ? InteractionHandle
                    : IslandWindowInterop.HwndTopMost;
                Win32.SetWindowPos(
                    VisualHandle,
                    insertAfter,
                    bounds.Left,
                    bounds.Top,
                    Math.Max(1, bounds.Width),
                    Math.Max(1, bounds.Height),
                    flags);
                _visualBounds = bounds;
                _visualVisible = true;
            }
        }
        else if (_visualVisible)
        {
            Win32.ShowWindow(VisualHandle, 0);
            _visualVisible = false;
        }
    }

    public void UpdateInteraction(Win32.Rect bounds, bool visible, bool clickThrough, int radius = 0)
    {
        if (!visible || clickThrough)
        {
            SetClickThrough(true);
            if (_interactionVisible)
            {
                Win32.ShowWindow(InteractionHandle, 0);
                _interactionVisible = false;
            }

            return;
        }

        if (_interactionBounds.Width != bounds.Width || _interactionBounds.Height != bounds.Height || _cornerRadius != radius)
        {
            SetRoundedRegion(InteractionHandle, bounds, radius);
            _cornerRadius = radius;
        }

        SetClickThrough(false);
        const uint baseFlags = 0x0010 | 0x0200;
        uint flags = baseFlags | (_interactionVisible ? 0u : 0x0040u);
        if (!_interactionVisible || !_interactionBounds.Equals(bounds))
        {
            Win32.SetWindowPos(
                InteractionHandle,
                IslandWindowInterop.HwndTopMost,
                bounds.Left,
                bounds.Top,
                Math.Max(1, bounds.Width),
                Math.Max(1, bounds.Height),
                flags);
            _interactionBounds = bounds;
            _interactionVisible = true;
        }
    }

    public void SetClickThrough(bool clickThrough)
    {
        if (_clickThrough == clickThrough) return;
        _clickThrough = clickThrough;
        IslandWindowInterop.SetWindowClickThrough(InteractionHandle, clickThrough);
    }

    public void CommitFrame() => DesktopRendering.Context.Controller.Commit();

    public void Dispose()
    {
        _acrylic?.Dispose();
        _glassBridge?.Dispose();
        _glassIsland?.Dispose();
        _glassRoot?.Dispose();
        _interactionWindow.Dispose();
        _bridge.Dispose();
        _island.Dispose();
        Surface.Dispose();
        _visualWindow.Dispose();
    }

    [LibraryImport("gdi32.dll")]
    private static partial nint GetStockObject(int objectId);
}
