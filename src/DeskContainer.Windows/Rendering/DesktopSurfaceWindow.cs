using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;

namespace DeskContainer.Windows;

public sealed partial class DesktopSurfaceWindow : IDisposable
{
    private readonly Window _window;
    private readonly ScaleTransform _pixelTransform = new();
    public Canvas Surface { get; } = new() { IsHitTestVisible = false };
    public nint Handle { get; }

    public DesktopSurfaceWindow(string title, uint extendedStyle, Win32.Rect bounds, nint owner,
        Func<uint, nuint, nint, nint?> procedure, Action<Exception> reportFailure)
    {
        DesktopRendering.Initialize();
        _window = new Window
        {
            Title = title,
            WindowDecorations = WindowDecorations.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            CanResize = false,
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            Position = new PixelPoint(-30000, -30000),
            Width = Math.Max(1, bounds.Width),
            Height = Math.Max(1, bounds.Height),
            Content = new LayoutTransformControl { Child = Surface, LayoutTransform = _pixelTransform },
        };
        TextOptions.SetTextRenderingMode(Surface, TextRenderingMode.Antialias);
        TextOptions.SetTextHintingMode(Surface, TextHintingMode.Strong);
        RenderOptions.SetBitmapInterpolationMode(Surface, BitmapInterpolationMode.HighQuality);
        _window.ScalingChanged += (_, _) => UpdateScale();
        UpdateScale();
        Win32Properties.AddWindowStylesCallback(_window, (style, ex) =>
            (style, ex | (extendedStyle & ~0x00200000u)));
        Handle = _window.TryGetPlatformHandle()?.Handle ?? throw new InvalidOperationException("无法创建桌面绘制窗口。");

        try
        {
            // Avalonia 12 registers a unique class for each HWND. Let Windows generate
            // the same double-click messages as our original native desktop windows.
            const int classStyleIndex = -26; // GCL_STYLE
            const int doubleClicks = 0x0008; // CS_DBLCLKS
            nuint style = GetClassLongPtr(Handle, classStyleIndex);
            if ((style & doubleClicks) == 0 &&
                SetClassLongPtr(Handle, classStyleIndex, unchecked((nint)(style | doubleClicks))) == 0 &&
                Marshal.GetLastPInvokeError() != 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            _window.Show();
            Win32.ShowWindow(Handle, 0);
            if (owner != 0) SetWindowLongPtr(Handle, -8, owner);
            if (Win32.SetWindowPos(Handle, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x14) == 0)
                throw new Win32Exception("无法定位桌面绘制窗口。");

            // The desktop's native OLE target registers on this HWND after it is created.
            int revoke = RevokeDragDrop(Handle);
            if (revoke < 0 && revoke != unchecked((int)0x80040100)) Marshal.ThrowExceptionForHR(revoke);
            Win32Properties.AddWndProcHookCallback(_window, (nint hwnd, uint message, nint wp, nint lp, ref bool handled) =>
            {
                try
                {
                    var result = procedure(message, unchecked((nuint)wp), lp);
                    if (result.HasValue && message is not (0x000F or 0x0005 or 0x02E0))
                    {
                        handled = true;
                        return result.Value;
                    }
                }
                catch (Exception error) { reportFailure(error); }
                return 0;
            });
        }
        catch
        {
            _window.Close();
            throw;
        }
    }

    public Task WhenRendered()
    {
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Render);
        var visual = ElementComposition.GetElementVisual(Surface)
            ?? throw new InvalidOperationException("桌面绘制窗口尚未就绪。");
        return visual.Compositor.RequestCompositionBatchCommitAsync().Rendered;
    }

    private void UpdateScale() =>
        _pixelTransform.ScaleX = _pixelTransform.ScaleY = 1 / _window.RenderScaling;

    public bool PlaceAbove(nint below) => NativeWindow.PlaceAbove(Handle, below);
    public void Dispose() => _window.Close();

    [LibraryImport("ole32.dll")] private static partial int RevokeDragDrop(nint hwnd);
    [LibraryImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static partial nuint GetClassLongPtr(nint hwnd, int index);
    [LibraryImport("user32.dll", EntryPoint = "SetClassLongPtrW", SetLastError = true)]
    private static partial nuint SetClassLongPtr(nint hwnd, int index, nint value);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);
}
