using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

// Hosts a click-through native Win32 window with Windows 11 Acrylic blur-behind
// matching the native taskbar's frosted glass material, theme tint, rounded corners,
// and soft DWM shadow. Separate from DesktopSurfaceWindow because DesktopChildSiteBridge
// suppresses window-level accent blur on its own host HWND.
public sealed partial class LiquidGlassBackdropWindow : IDisposable
{
    private const int WcaAccentPolicy = 19;
    private const int AccentEnableAcrylicBlurBehind = 4;
    private const int AccentFlagDrawAllBorders = 2;
    private const uint DwmwaWindowCornerPreference = 33;
    private const uint DwmwaBorderColor = 34;
    private const uint DwmwaUseImmersiveDarkMode = 20;
    private const uint DwmwcpRound = 2;
    private const uint DwmwaColorNone = 0xFFFFFFFE;

    // ABGR tint matching native Windows 11 taskbar acrylic:
    // Dark: #202020 @ 55% (0x8C), Light: #F3F3F3 @ 65% (0xA6).
    private const uint DarkAcrylicAbgr = 0x8C202020u;
    private const uint LightAcrylicAbgr = 0xA6F3F3F3u;

    private readonly NativeWindow _window;
    private bool _visible;
    private bool? _lastLight;

    public nint Handle => _window.Handle;

    private LiquidGlassBackdropWindow(NativeWindow window) => _window = window;

    public static LiquidGlassBackdropWindow? TryCreate(Action<Exception> reportFailure, Action<Exception>? onFallback = null)
    {
        if (!DesktopAppearance.IsTransparencyEnabled() || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134))
            return null;

        NativeWindow? window = null;
        try
        {
            const uint popup = 0x80000000;
            const uint extendedStyle = 0x00200000 | 0x00000020 | 0x00000080 | 0x08000000; // NOREDIRECTIONBITMAP | TRANSPARENT | TOOLWINDOW | NOACTIVATE
            window = new NativeWindow("", popup, extendedStyle, new(0, 0, 1, 1), 0, Procedure, reportFailure);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                uint round = DwmwcpRound;
                uint noBorder = DwmwaColorNone;
                Win32.DwmSetWindowAttribute(window.Handle, DwmwaWindowCornerPreference, in round, sizeof(uint));
                Win32.DwmSetWindowAttribute(window.Handle, DwmwaBorderColor, in noBorder, sizeof(uint));
            }
            var backdrop = new LiquidGlassBackdropWindow(window);
            if (!backdrop.ApplyTheme(DesktopAppearance.IsSystemTaskbarLight()))
            {
                window.Dispose();
                return null;
            }
            return backdrop;
        }
        catch (Exception error)
        {
            onFallback?.Invoke(error);
            window?.Dispose();
            return null;
        }
    }

    public bool ApplyTheme(bool light)
    {
        if (_lastLight == light) return true;
        uint dark = light ? 0u : 1u;
        Win32.DwmSetWindowAttribute(_window.Handle, DwmwaUseImmersiveDarkMode, in dark, sizeof(uint));
        if (!SetAccent(_window.Handle, AccentEnableAcrylicBlurBehind, AccentFlagDrawAllBorders,
                light ? LightAcrylicAbgr : DarkAcrylicAbgr))
            return false;
        _lastLight = light;
        return true;
    }

    public void ShowBelow(nint ownerPlate, Win32.Rect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            Hide();
            return;
        }
        if (Win32.SetWindowPos(_window.Handle, ownerPlate, bounds.Left, bounds.Top,
                bounds.Width, bounds.Height, 0x0050u) != 0)
        {
            _visible = true;
        }
    }

    public void MarkVisible(bool visible) => _visible = visible;

    public void SetClipHeight(int width, int visibleHeight, int fullHeight)
    {
        if (visibleHeight >= fullHeight)
        {
            Win32.SetWindowRgn(_window.Handle, 0, 1);
            return;
        }
        if (visibleHeight <= 0)
        {
            nint empty = Win32.CreateRectRgn(0, 0, 0, 0);
            if (empty != 0 && Win32.SetWindowRgn(_window.Handle, empty, 1) == 0) Win32.DeleteObject(empty);
            return;
        }
        nint region = Win32.CreateRectRgn(0, 0, width, visibleHeight);
        if (region != 0 && Win32.SetWindowRgn(_window.Handle, region, 1) == 0) Win32.DeleteObject(region);
    }

    public void Hide()
    {
        if (!_visible) return;
        Win32.ShowWindow(_window.Handle, 0);
        _visible = false;
    }

    public void Dispose()
    {
        Hide();
        _window.Dispose();
    }

    private static nint? Procedure(uint message, nuint wp, nint lp) => message switch
    {
        0x0084 => -1, // HTTRANSPARENT
        0x0021 => 3,  // MA_NOACTIVATE
        0x0010 => 0,  // WM_CLOSE
        _ => null,
    };

    private static unsafe bool SetAccent(nint hwnd, int state, int flags, uint gradientColor)
    {
        var accent = new AccentPolicy
        {
            AccentState = state,
            AccentFlags = flags,
            GradientColor = gradientColor,
        };
        var data = new WindowCompositionAttributeData
        {
            Attribute = WcaAccentPolicy,
            Data = &accent,
            SizeOfData = sizeof(AccentPolicy),
        };
        return SetWindowCompositionAttribute(hwnd, ref data) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WindowCompositionAttributeData
    {
        public int Attribute;
        public void* Data;
        public int SizeOfData;
    }

    [LibraryImport("user32.dll")]
    private static partial int SetWindowCompositionAttribute(nint hwnd, ref WindowCompositionAttributeData data);
}
