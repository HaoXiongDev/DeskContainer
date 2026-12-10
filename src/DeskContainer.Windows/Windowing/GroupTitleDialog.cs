using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DeskContainer.Windows;

public static unsafe partial class GroupTitleDialog
{
    private const int EditId = 100;
    private const uint AnimTimerId = 1;
    private const uint WmMouseLeave = 0x02A3;
    private const uint WmKeyDown = 0x0100;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmCommand = 0x0111;
    private const uint WmTimer = 0x0113;
    private const uint EnSetFocus = 0x0100;
    private const uint EnKillFocus = 0x0200;
    private const uint EnChange = 0x0300;
    private const uint VkTab = 0x09;
    private const uint VkReturn = 0x0D;
    private const uint VkShift = 0x10;
    private const uint VkEscape = 0x1B;
    private const uint VkSpace = 0x20;
    private const string PopoverClassName = "DeskContainer.TitlePopover";
    private const string EditHostClassName = "DeskContainer.TitleEditHost";

    private static readonly Dictionary<nint, PopoverState> ActivePopovers = [];
    private static readonly Dictionary<nint, PopoverState> ActiveEditHosts = [];
    private static bool _classesRegistered;

    public const int MaximumLength = 128;

    public static string? Show(string initialTitle, bool light) =>
        Show(initialTitle, light, anchor: null);

    public static string? Show(string initialTitle, bool light, Win32.Rect? anchor) =>
        Show(initialTitle, light, anchor, MaximumLength, null);

    public static string? ShowFileName(string name, bool light, Win32.Rect anchor)
        => ShowFileName(name, light, anchor, selectWholeName: false);

    public static string? ShowFileName(string name, bool light, Win32.Rect anchor, bool selectWholeName)
    {
        string extension = Path.GetExtension(name);
        return Show(name, light, anchor, 255, selectWholeName || extension.Length == name.Length
            ? null : name.Length - extension.Length);
    }

    private static string? Show(string initialTitle, bool light, Win32.Rect? anchor, int maxLength, int? selectionEnd)
    {
        EnsureClassesRegistered();

        Win32.GetCursorPos(out var cursor);
        var monitorPoint = anchor is { } rect
            ? new Win32.Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2)
            : cursor;
        var monitor = DesktopCoordinates.GetMonitorAtPoint(monitorPoint)
            ?? DesktopCoordinates.GetMonitorAtCursor();
        uint dpi = monitor?.Dpi ?? 96u;
        var workArea = monitor?.WorkArea ?? new Win32.Rect(0, 0,
            Math.Max(800, Win32.GetSystemMetrics(0)),
            Math.Max(600, Win32.GetSystemMetrics(1)));
        var bounds = ComputeBounds(anchor, cursor, workArea, dpi);
        var palette = CreatePalette(light, ReadSystemAccentPalette());

        using var state = new PopoverState(initialTitle, light, dpi, bounds, palette, maxLength, selectionEnd);
        state.ShowAndRun();
        if (state.Failure is { } failure)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
        return state.Confirmed ? state.Title : null;
    }

    internal static Win32.Rect ComputeBounds(Win32.Rect? anchor, Win32.Point fallbackCursor, Win32.Rect workArea, uint dpi)
    {
        int margin = Scale(12, dpi);
        int gap = Scale(6, dpi);
        int height = Scale(56, dpi);
        int maxAvailableWidth = Math.Max(Scale(240, dpi), workArea.Width - 2 * margin);
        int desiredWidth = anchor is { } rect
            ? Math.Clamp(rect.Width, Scale(296, dpi), Scale(360, dpi))
            : Scale(312, dpi);
        int width = Math.Min(desiredWidth, maxAvailableWidth);

        int x;
        int y;
        if (anchor is { } anchorRect)
        {
            x = anchorRect.Width >= width
                ? anchorRect.Left
                : anchorRect.Left + (anchorRect.Width - width) / 2;
            y = anchorRect.Bottom + gap;
            if (y + height > workArea.Bottom - margin)
            {
                y = anchorRect.Top - gap - height;
            }
        }
        else
        {
            x = fallbackCursor.X - width / 2;
            y = fallbackCursor.Y - height / 2;
        }

        int minX = workArea.Left + margin;
        int maxX = Math.Max(minX, workArea.Right - margin - width);
        int minY = workArea.Top + margin;
        int maxY = Math.Max(minY, workArea.Bottom - margin - height);
        return new Win32.Rect(Math.Clamp(x, minX, maxX), Math.Clamp(y, minY, maxY), width, height);
    }

    internal static DialogPalette CreatePalette(bool light, ReadOnlySpan<byte> accentPalette)
    {
        // WinUI AccentButtonStyle uses SystemAccentColorDark1 in Light and Light2 in Dark.
        // Explorer's AccentPalette stores each entry as four bytes, in RGB order.
        int offset = (light ? 4 : 1) * 4;
        uint accent = accentPalette.Length >= offset + 3
            ? 0xFF000000u | ((uint)accentPalette[offset] << 16) | ((uint)accentPalette[offset + 1] << 8) | accentPalette[offset + 2]
            : light ? 0xFF005FB8u : 0xFF60CDFFu;
        uint accentRgb = accent & 0x00FFFFFFu;
        uint accentHover = 0xE6000000u | accentRgb;
        uint accentPressed = 0xCC000000u | accentRgb;

        return light
            ? new DialogPalette(
                FallbackSurface: 0xFFF9F9F9u,
                FallbackBorder: 0x24000000u,
                InputFill: 0xFFFFFFFFu,
                InputColorRef: 0x00FFFFFFu,
                TextColorRef: 0x001A1A1Au,
                InputBorder: 0x1A000000u,
                InputBottomRest: 0x45000000u,
                Accent: accent,
                AccentHover: accentHover,
                AccentPressed: accentPressed,
                AccentGlyph: 0xFFFFFFFFu,
                AccentGlyphPressed: 0xB3FFFFFFu,
                DisabledFill: 0x37000000u,
                DisabledGlyph: 0xFFFFFFFFu,
                GhostRest: 0xB3FFFFFFu,
                GhostHover: 0x80F9F9F9u,
                GhostPressed: 0x4DF9F9F9u,
                GhostBorder: 0x0F000000u,
                GhostGlyph: 0xE4000000u,
                GhostGlyphPressed: 0x9E000000u,
                FocusRing: 0xCC000000u,
                ErrorAccent: 0xFFC42B1Cu)
            : new DialogPalette(
                FallbackSurface: 0xFF2B2B2Bu,
                FallbackBorder: 0x22FFFFFFu,
                InputFill: 0xFF1F1F1Fu,
                InputColorRef: 0x001F1F1Fu,
                TextColorRef: 0x00F5F5F5u,
                InputBorder: 0x1CFFFFFFu,
                InputBottomRest: 0x48FFFFFFu,
                Accent: accent,
                AccentHover: accentHover,
                AccentPressed: accentPressed,
                AccentGlyph: 0xFF000000u,
                AccentGlyphPressed: 0x80000000u,
                DisabledFill: 0x28FFFFFFu,
                DisabledGlyph: 0x87FFFFFFu,
                GhostRest: 0x0FFFFFFFu,
                GhostHover: 0x15FFFFFFu,
                GhostPressed: 0x08FFFFFFu,
                GhostBorder: 0x12FFFFFFu,
                GhostGlyph: 0xFFFFFFFFu,
                GhostGlyphPressed: 0xC5FFFFFFu,
                FocusRing: 0xD8FFFFFFu,
                ErrorAccent: 0xFFFF99A4u);
    }

    private static byte[] ReadSystemAccentPalette()
    {
        try
        {
            return Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent",
                "AccentPalette", null) as byte[] ?? [];
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return [];
        }
    }

    private static bool IsTransparencyEnabled()
    {
        try
        {
            return Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency", 1) is not 0;
        }
        catch
        {
            return true;
        }
    }

    private static int Scale(int dip, uint dpi) => (int)Math.Round(dip * dpi / 96d);

    internal static uint LerpColor(uint from, uint to, float amount)
    {
        float t = Math.Clamp(amount, 0f, 1f);
        return (Mix(24) << 24) | (Mix(16) << 16) | (Mix(8) << 8) | Mix(0);

        uint Mix(int shift)
        {
            int start = (byte)(from >> shift);
            int end = (byte)(to >> shift);
            return (uint)MathF.Round(start + (end - start) * t);
        }
    }

    private static void EnsureClassesRegistered()
    {
        if (_classesRegistered)
        {
            return;
        }

        nint instance = Win32.GetModuleHandle(null);
        fixed (char* popoverName = PopoverClassName, editHostName = EditHostClassName)
        {
            var popoverClass = new Win32.WindowClass
            {
                Size = (uint)sizeof(Win32.WindowClass),
                Style = 8, // CS_DBLCLKS
                Procedure = &PopoverProcedure,
                Instance = instance,
                ClassName = popoverName,
                Cursor = Win32.LoadCursor(0, 32512),
            };
            if (Win32.RegisterClassEx(ref popoverClass) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            var editHostClass = new Win32.WindowClass
            {
                Size = (uint)sizeof(Win32.WindowClass),
                Style = 0,
                Procedure = &EditHostProcedure,
                Instance = instance,
                ClassName = editHostName,
                Cursor = Win32.LoadCursor(0, 32513),
            };
            if (Win32.RegisterClassEx(ref editHostClass) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
        _classesRegistered = true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint PopoverProcedure(nint hwnd, uint message, nuint wp, nint lp)
    {
        if (ActivePopovers.TryGetValue(hwnd, out var state))
        {
            try
            {
                if (state.HandlePopoverMessage(message, wp, lp) is { } handled)
                {
                    return handled;
                }
            }
            catch (Exception error)
            {
                state.Failure = error;
                state.Finish(confirmed: false);
                return 0;
            }
        }
        return Win32.DefWindowProc(hwnd, message, wp, lp);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint EditHostProcedure(nint hwnd, uint message, nuint wp, nint lp)
    {
        if (ActiveEditHosts.TryGetValue(hwnd, out var state))
        {
            try
            {
                if (state.HandleEditHostMessage(message, wp, lp) is { } handled)
                {
                    return handled;
                }
            }
            catch (Exception error)
            {
                state.Failure = error;
                state.Finish(confirmed: false);
                return 0;
            }
        }
        return Win32.DefWindowProc(hwnd, message, wp, lp);
    }

    private sealed class PopoverState : IDisposable
    {
        private readonly bool _light;
        private readonly int _maxLength;
        private readonly int? _selectionEnd;
        private readonly uint _dpi;
        private readonly Win32.Rect _bounds;
        private readonly DialogPalette _palette;
        private readonly bool _animationsEnabled;
        private readonly nuint _gdipToken;
        private readonly nint _inputBrush;
        private readonly nint _font;
        private readonly GroupBitmap _buffer;
        private readonly Win32.Rect _inputRect;
        private readonly Win32.Rect _confirmRect;
        private readonly Win32.Rect _cancelRect;
        private readonly nint _arrowCursor;
        private readonly nint _ibeamCursor;

        private nint _popup;
        private nint _editHost;
        private nint _edit;
        private nint _tooltip;
        private bool _acrylicActive;
        private bool _readyForDeactivate;
        private bool _done;
        private bool _timerRunning;
        private bool _trackingLeave;
        private bool _inputFocused = true;
        private bool _canConfirm;
        private bool _keyboardFocusVisible;
        private FocusTarget _focusTarget = FocusTarget.Input;
        private HitTarget _hoverTarget = HitTarget.None;
        private HitTarget _pressedTarget = HitTarget.None;
        private Win32.Point _lastMousePoint;
        private float _confirmHover;
        private float _confirmPress;
        private float _cancelHover;
        private float _cancelPress;
        private float _invalidFlash;
        private long _lastTickMs;

        public PopoverState(string initialTitle, bool light, uint dpi, Win32.Rect bounds, DialogPalette palette,
            int maxLength, int? selectionEnd)
        {
            _maxLength = maxLength;
            _selectionEnd = selectionEnd;
            Title = TrimTitle(initialTitle);
            _canConfirm = !string.IsNullOrWhiteSpace(Title);
            _light = light;
            _dpi = dpi;
            _bounds = bounds;
            _palette = palette;
            _animationsEnabled = ReadAnimationsEnabled();
            _arrowCursor = Win32.LoadCursor(0, 32512);
            _ibeamCursor = Win32.LoadCursor(0, 32513);

            var startup = new GdiplusStartupInput { GdiplusVersion = 1 };
            int status = GdiplusStartup(out _gdipToken, in startup, 0);
            if (status != 0)
            {
                throw new InvalidOperationException($"无法初始化 GDI+ ({status})。");
            }

            _inputBrush = Win32.CreateSolidBrush(_palette.InputColorRef);
            _font = CreateUiFont(dpi);
            _buffer = new GroupBitmap(bounds.Width, bounds.Height);

            int pad = Scale(10, dpi);
            int rowHeight = bounds.Height - 2 * pad;
            int confirmWidth = Scale(36, dpi);
            int cancelWidth = Scale(34, dpi);
            int gapMain = Scale(8, dpi);
            int gapButtons = Scale(6, dpi);

            _cancelRect = new Win32.Rect(bounds.Width - pad - cancelWidth, pad, cancelWidth, rowHeight);
            _confirmRect = new Win32.Rect(_cancelRect.Left - gapButtons - confirmWidth, pad, confirmWidth, rowHeight);
            _inputRect = new Win32.Rect(pad, pad, _confirmRect.Left - gapMain - pad, rowHeight);
        }

        public string Title { get; private set; }
        public bool Confirmed { get; private set; }
        public Exception? Failure { get; set; }

        public void ShowAndRun()
        {
            nint instance = Win32.GetModuleHandle(null);
            const uint popupStyle = 0x82040000u; // WS_POPUP | WS_CLIPCHILDREN | WS_THICKFRAME
            const uint popupExStyle = 0x00000088u; // WS_EX_TOOLWINDOW | WS_EX_TOPMOST
            _popup = Win32.CreateWindowEx(popupExStyle, PopoverClassName, "重命名分组", popupStyle,
                _bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height, 0, 0, instance, 0);
            if (_popup == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            ActivePopovers.Add(_popup, this);

            ConfigureWindowBackdrop();
            CreateEditorControls(instance);
            CreateTooltips(instance);

            Win32.ShowWindow(_popup, 5); // SW_SHOW
            Win32.SetForegroundWindow(_popup);
            SetFocus(_edit);
            _readyForDeactivate = true;
            Win32.InvalidateRect(_popup, 0, 0);
            Win32.UpdateWindow(_popup);

            RunModalLoop();
        }

        private void ConfigureWindowBackdrop()
        {
            uint darkMode = _light ? 0u : 1u;
            Win32.DwmSetWindowAttribute(_popup, 20, in darkMode, sizeof(uint)); // DWMWA_USE_IMMERSIVE_DARK_MODE

            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                uint cornerPreference = 2u; // DWMWCP_ROUND
                Win32.DwmSetWindowAttribute(_popup, 33, in cornerPreference, sizeof(uint)); // DWMWA_WINDOW_CORNER_PREFERENCE
            }

            if (IsTransparencyEnabled() && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
            {
                uint transientAcrylic = 3u; // DWMSBT_TRANSIENTWINDOW
                if (Win32.DwmSetWindowAttribute(_popup, 38, in transientAcrylic, sizeof(uint)) >= 0)
                {
                    var fullFrame = new Margins(-1, -1, -1, -1);
                    if (DwmExtendFrameIntoClientArea(_popup, in fullFrame) >= 0)
                    {
                        _acrylicActive = true;
                    }
                }
            }

            if (!_acrylicActive)
            {
                var shadowMargin = new Margins(0, 0, 0, 1);
                DwmExtendFrameIntoClientArea(_popup, in shadowMargin);
            }

            const uint frameChangedFlags = 0x0027; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_FRAMECHANGED
            Win32.SetWindowPos(_popup, 0, 0, 0, 0, 0, frameChangedFlags);
        }

        private void CreateEditorControls(nint instance)
        {
            int textHeight = MeasureFontHeight(_font, _dpi);
            int horizontalPadding = Scale(11, _dpi);
            int availableHeight = Math.Max(textHeight, _inputRect.Height - Scale(4, _dpi));
            int editY = _inputRect.Top + Math.Max(Scale(2, _dpi), (availableHeight - textHeight) / 2);
            int editX = _inputRect.Left + horizontalPadding;
            int editWidth = Math.Max(20, _inputRect.Width - 2 * horizontalPadding);

            uint hostExStyle = _acrylicActive ? 0x00080000u : 0u; // WS_EX_LAYERED keeps child EDIT opaque over Acrylic
            _editHost = Win32.CreateWindowEx(hostExStyle, EditHostClassName, "", 0x52000000u,
                editX, editY, editWidth, textHeight, _popup, 0, instance, 0);
            if (_editHost == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            ActiveEditHosts.Add(_editHost, this);

            if (_acrylicActive)
            {
                Win32.SetLayeredWindowAttributes(_editHost, 0, 255, 2); // LWA_ALPHA
            }

            _edit = Win32.CreateWindowEx(0, "EDIT", "", 0x50000080u,
                0, 0, editWidth, textHeight, _editHost, EditId, instance, 0);
            if (_edit == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            if (_font != 0)
            {
                Win32.SendMessage(_edit, 0x0030, (nuint)_font, 0); // WM_SETFONT
            }
            Win32.SendMessage(_edit, 0x00C5, (nuint)_maxLength, 0); // EM_SETLIMITTEXT
            Win32.SendMessage(_edit, 0x00D3, 0x0003, 0); // EM_SETMARGINS (EC_LEFTMARGIN | EC_RIGHTMARGIN)
            Win32.SetWindowText(_edit, Title);
            Win32.SendMessage(_edit, 0x00B1, 0, _selectionEnd ?? -1); // EM_SETSEL
        }

        private void CreateTooltips(nint instance)
        {
            _tooltip = Win32.CreateWindowEx(0x00000008u, "tooltips_class32", "", 0x80000003u,
                unchecked((int)0x80000000), unchecked((int)0x80000000),
                unchecked((int)0x80000000), unchecked((int)0x80000000),
                _popup, 0, instance, 0);
            if (_tooltip == 0)
            {
                return;
            }

            Win32.SendMessage(_tooltip, 0x0418, 0, Scale(260, _dpi)); // TTM_SETMAXTIPWIDTH
            RegisterToolTip(1, _confirmRect, "保存 (Enter)");
            RegisterToolTip(2, _cancelRect, "取消 (Esc)");
        }

        private void RegisterToolTip(nuint id, Win32.Rect bounds, string text)
        {
            fixed (char* tipText = text)
            {
                var info = new ToolInfo
                {
                    Size = (uint)sizeof(ToolInfo),
                    Flags = 0x0010, // TTF_SUBCLASS
                    Window = _popup,
                    Id = id,
                    Bounds = bounds,
                    Text = tipText,
                };
                Win32.SendMessage(_tooltip, 0x0432, 0, (nint)(&info)); // TTM_ADDTOOLW
            }
        }

        private void RunModalLoop()
        {
            while (!_done)
            {
                int status = Win32.GetMessage(out var message, 0, 0, 0);
                if (status < 0)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
                if (status == 0)
                {
                    Win32.PostQuitMessage((int)message.WParam);
                    Finish(confirmed: false);
                    break;
                }

                if (HandleModalMessage(in message))
                {
                    continue;
                }

                Win32.TranslateMessage(in message);
                Win32.DispatchMessage(in message);
            }
        }

        private bool HandleModalMessage(in Win32.Message message)
        {
            if (message.Id is not (WmKeyDown or WmSysKeyDown))
            {
                return false;
            }
            if (message.Hwnd != _edit && message.Hwnd != _editHost && message.Hwnd != _popup)
            {
                return false;
            }

            uint key = (uint)message.WParam;
            switch (key)
            {
                case VkEscape:
                    Finish(confirmed: false);
                    return true;
                case VkReturn:
                    if (_focusTarget == FocusTarget.Cancel)
                    {
                        Finish(confirmed: false);
                    }
                    else
                    {
                        TryCommit();
                    }
                    return true;
                case VkTab:
                    bool reverse = Win32.GetAsyncKeyState((int)VkShift) < 0;
                    CycleFocus(reverse);
                    return true;
                case VkSpace when _focusTarget != FocusTarget.Input:
                    if (_focusTarget == FocusTarget.Confirm)
                    {
                        TryCommit();
                    }
                    else if (_focusTarget == FocusTarget.Cancel)
                    {
                        Finish(confirmed: false);
                    }
                    return true;
                default:
                    return false;
            }
        }

        public nint? HandleEditHostMessage(uint message, nuint wp, nint lp)
        {
            switch (message)
            {
                case 0x0014: // WM_ERASEBKGND
                    Win32.GetClientRect(_editHost, out var client);
                    Win32.FillRect((nint)wp, in client, _inputBrush);
                    return 1;
                case 0x0133: // WM_CTLCOLOREDIT
                    Win32.SetTextColor((nint)wp, _palette.TextColorRef);
                    SetBkColor((nint)wp, _palette.InputColorRef);
                    return _inputBrush;
                case WmCommand when (ushort)wp == EditId:
                    uint code = (ushort)(wp >> 16);
                    if (code == EnChange)
                    {
                        string current = ReadEditTitle();
                        bool valid = current.Length > 0;
                        if (valid != _canConfirm)
                        {
                            _canConfirm = valid;
                            Win32.InvalidateRect(_popup, 0, 0);
                        }
                    }
                    else if (code == EnSetFocus)
                    {
                        _inputFocused = true;
                        _focusTarget = FocusTarget.Input;
                        Win32.InvalidateRect(_popup, 0, 0);
                    }
                    else if (code == EnKillFocus)
                    {
                        _inputFocused = false;
                        Win32.InvalidateRect(_popup, 0, 0);
                    }
                    return 0;
                default:
                    return null;
            }
        }

        public nint? HandlePopoverMessage(uint message, nuint wp, nint lp)
        {
            switch (message)
            {
                case 0x0024: // WM_GETMINMAXINFO
                    ((Win32.MinMaxInfo*)lp)->MinTrack = new Win32.Point(1, 1);
                    return 0;
                case 0x0083 when wp != 0: // WM_NCCALCSIZE
                    return 0;
                case 0x0084: // WM_NCHITTEST
                    return 1; // HTCLIENT
                case 0x0014: // WM_ERASEBKGND
                    return 1;
                case 0x0020: // WM_SETCURSOR
                    if ((ushort)lp == 1)
                    {
                        Win32.GetCursorPos(out var cursor);
                        Win32.ScreenToClient(_popup, ref cursor);
                        Win32.SetCursor(Contains(_inputRect, cursor) ? _ibeamCursor : _arrowCursor);
                        return 1;
                    }
                    return null;
                case 0x000F: // WM_PAINT
                    PaintPopover();
                    return 0;
                case 0x0200: // WM_MOUSEMOVE
                    OnMouseMove(ClientPoint(lp));
                    return 0;
                case WmMouseLeave:
                    _trackingLeave = false;
                    SetHoverTarget(HitTarget.None);
                    return 0;
                case 0x0201: // WM_LBUTTONDOWN
                    OnMouseDown(ClientPoint(lp));
                    return 0;
                case 0x0202: // WM_LBUTTONUP
                    OnMouseUp(ClientPoint(lp));
                    return 0;
                case 0x0215: // WM_CAPTURECHANGED
                    if (_pressedTarget != HitTarget.None)
                    {
                        _pressedTarget = HitTarget.None;
                        StartAnimationIfNeeded();
                        Win32.InvalidateRect(_popup, 0, 0);
                    }
                    return 0;
                case WmTimer when wp == AnimTimerId:
                    TickAnimation();
                    return 0;
                case 0x0006: // WM_ACTIVATE
                    if (_readyForDeactivate && !_done && (wp & 0xFFFF) == 0 && lp != _tooltip)
                    {
                        Finish(confirmed: false);
                    }
                    return 0;
                case 0x0010: // WM_CLOSE
                    Finish(confirmed: false);
                    return 0;
                default:
                    return null;
            }
        }

        private void OnMouseMove(Win32.Point point)
        {
            if (!_trackingLeave)
            {
                var track = new TrackMouseEventInfo
                {
                    Size = (uint)sizeof(TrackMouseEventInfo),
                    Flags = 0x00000002, // TME_LEAVE
                    Window = _popup,
                };
                _trackingLeave = TrackMouseEvent(ref track) != 0;
            }

            if (_pressedTarget != HitTarget.None)
            {
                int padding = Scale(8, _dpi);
                bool wasInside = HitTestButtons(_lastMousePoint, padding) == _pressedTarget;
                bool isInside = HitTestButtons(point, padding) == _pressedTarget;
                _lastMousePoint = point;
                if (wasInside != isInside)
                {
                    StartAnimationIfNeeded();
                    Win32.InvalidateRect(_popup, 0, 0);
                }
                return;
            }

            _lastMousePoint = point;
            SetHoverTarget(HitTestButtons(point, padding: 0));
        }

        private void OnMouseDown(Win32.Point point)
        {
            _lastMousePoint = point;
            _keyboardFocusVisible = false;
            var hit = HitTestButtons(point, padding: 0);
            if (hit != HitTarget.None)
            {
                _pressedTarget = hit;
                Win32.SetCapture(_popup);
                StartAnimationIfNeeded();
                Win32.InvalidateRect(_popup, 0, 0);
                return;
            }

            if (Contains(_inputRect, point))
            {
                _focusTarget = FocusTarget.Input;
                SetFocus(_edit);
                Win32.InvalidateRect(_popup, 0, 0);
            }
        }

        private void OnMouseUp(Win32.Point point)
        {
            _lastMousePoint = point;
            if (_pressedTarget == HitTarget.None)
            {
                return;
            }

            var pressed = _pressedTarget;
            _pressedTarget = HitTarget.None;
            if (Win32.GetCapture() == _popup)
            {
                Win32.ReleaseCapture();
            }

            var releasedOn = HitTestButtons(point, padding: Scale(8, _dpi));
            SetHoverTarget(HitTestButtons(point, padding: 0));
            StartAnimationIfNeeded();
            Win32.InvalidateRect(_popup, 0, 0);

            if (pressed == releasedOn)
            {
                if (pressed == HitTarget.Confirm)
                {
                    TryCommit();
                }
                else if (pressed == HitTarget.Cancel)
                {
                    Finish(confirmed: false);
                }
            }
        }

        private void SetHoverTarget(HitTarget target)
        {
            if (_hoverTarget == target)
            {
                return;
            }
            _hoverTarget = target;
            StartAnimationIfNeeded();
            Win32.InvalidateRect(_popup, 0, 0);
        }

        private HitTarget HitTestButtons(Win32.Point point, int padding)
        {
            if (_canConfirm && Contains(Inflate(_confirmRect, padding), point))
            {
                return HitTarget.Confirm;
            }
            if (Contains(Inflate(_cancelRect, padding), point))
            {
                return HitTarget.Cancel;
            }
            return HitTarget.None;
        }

        private void CycleFocus(bool reverse)
        {
            _keyboardFocusVisible = true;
            _focusTarget = (_focusTarget, reverse, _canConfirm) switch
            {
                (FocusTarget.Input, false, true) => FocusTarget.Confirm,
                (FocusTarget.Input, false, false) => FocusTarget.Cancel,
                (FocusTarget.Input, true, _) => FocusTarget.Cancel,
                (FocusTarget.Confirm, false, _) => FocusTarget.Cancel,
                (FocusTarget.Confirm, true, _) => FocusTarget.Input,
                (FocusTarget.Cancel, false, _) => FocusTarget.Input,
                (FocusTarget.Cancel, true, true) => FocusTarget.Confirm,
                (FocusTarget.Cancel, true, false) => FocusTarget.Input,
                _ => FocusTarget.Input,
            };

            SetFocus(_focusTarget == FocusTarget.Input ? _edit : _popup);
            Win32.InvalidateRect(_popup, 0, 0);
        }

        private void TryCommit()
        {
            string current = ReadEditTitle();
            if (current.Length == 0)
            {
                _canConfirm = false;
                _focusTarget = FocusTarget.Input;
                SetFocus(_edit);
                _invalidFlash = 1f;
                StartAnimationIfNeeded();
                Win32.InvalidateRect(_popup, 0, 0);
                return;
            }

            Title = current;
            Finish(confirmed: true);
        }

        public void Finish(bool confirmed)
        {
            if (_done)
            {
                return;
            }
            _done = true;
            Confirmed = confirmed;
            if (_timerRunning && _popup != 0)
            {
                Win32.KillTimer(_popup, AnimTimerId);
                _timerRunning = false;
            }
            if (_popup != 0)
            {
                Win32.PostMessage(_popup, 0, 0, 0);
            }
        }

        private void StartAnimationIfNeeded()
        {
            if (!_animationsEnabled)
            {
                ApplyTargetsImmediately();
                return;
            }
            if (_timerRunning || _popup == 0)
            {
                return;
            }
            _lastTickMs = Environment.TickCount64;
            _timerRunning = Win32.SetTimer(_popup, AnimTimerId, 16, 0) != 0;
        }

        private void ApplyTargetsImmediately()
        {
            bool confirmPressed = _canConfirm && _pressedTarget == HitTarget.Confirm
                && HitTestButtons(_lastMousePoint, Scale(8, _dpi)) == HitTarget.Confirm;
            bool cancelPressed = _pressedTarget == HitTarget.Cancel
                && HitTestButtons(_lastMousePoint, Scale(8, _dpi)) == HitTarget.Cancel;

            _confirmHover = _canConfirm && _hoverTarget == HitTarget.Confirm ? 1f : 0f;
            _confirmPress = confirmPressed ? 1f : 0f;
            _cancelHover = _hoverTarget == HitTarget.Cancel ? 1f : 0f;
            _cancelPress = cancelPressed ? 1f : 0f;
            _invalidFlash = 0f;
        }

        private void TickAnimation()
        {
            long now = Environment.TickCount64;
            float dt = Math.Clamp((now - _lastTickMs) / 1000f, 0.001f, 0.05f);
            _lastTickMs = now;

            float stepFast = dt / 0.11f;
            float stepFlash = dt / 0.55f;
            int pressPadding = Scale(8, _dpi);
            bool confirmPressed = _canConfirm && _pressedTarget == HitTarget.Confirm
                && HitTestButtons(_lastMousePoint, pressPadding) == HitTarget.Confirm;
            bool cancelPressed = _pressedTarget == HitTarget.Cancel
                && HitTestButtons(_lastMousePoint, pressPadding) == HitTarget.Cancel;

            bool moving = false;
            moving |= StepToward(ref _confirmHover, _canConfirm && _hoverTarget == HitTarget.Confirm ? 1f : 0f, stepFast);
            moving |= StepToward(ref _confirmPress, confirmPressed ? 1f : 0f, stepFast);
            moving |= StepToward(ref _cancelHover, _hoverTarget == HitTarget.Cancel ? 1f : 0f, stepFast);
            moving |= StepToward(ref _cancelPress, cancelPressed ? 1f : 0f, stepFast);
            moving |= StepToward(ref _invalidFlash, 0f, stepFlash);

            if (!moving)
            {
                Win32.KillTimer(_popup, AnimTimerId);
                _timerRunning = false;
            }
            Win32.InvalidateRect(_popup, 0, 0);
        }

        private static bool StepToward(ref float current, float target, float maxDelta)
        {
            if (Math.Abs(target - current) <= 0.001f)
            {
                current = target;
                return false;
            }
            float diff = target - current;
            float delta = Math.Sign(diff) * Math.Min(Math.Abs(diff), Math.Max(maxDelta * 1.4f * (0.4f + Math.Abs(diff)), 0.015f));
            current += delta;
            if (Math.Abs(target - current) <= 0.005f)
            {
                current = target;
                return false;
            }
            return true;
        }

        private void PaintPopover()
        {
            nint paintDc = Win32.BeginPaint(_popup, out var paint);
            try
            {
                RenderBuffer();
                Win32.GdiFlush();
                BitBlt(paintDc, 0, 0, _bounds.Width, _bounds.Height, _buffer.Dc, 0, 0, 0x00CC0020u); // SRCCOPY
            }
            finally
            {
                Win32.EndPaint(_popup, in paint);
            }
        }

        private void RenderBuffer()
        {
            const int pixelFormat32bppPargb = 0x000E200B;
            if (GdipCreateBitmapFromScan0(_bounds.Width, _bounds.Height, _bounds.Width * 4,
                    pixelFormat32bppPargb, _buffer.Bits, out nint gpBitmap) != 0)
            {
                return;
            }

            nint graphics = 0;
            try
            {
                if (GdipGetImageGraphicsContext(gpBitmap, out graphics) != 0)
                {
                    return;
                }

                GdipSetSmoothingMode(graphics, 4); // SmoothingModeAntiAlias
                GdipSetPixelOffsetMode(graphics, 2); // PixelOffsetModeHighQuality
                GdipGraphicsClear(graphics, _acrylicActive ? 0x00000000u : _palette.FallbackSurface);

                if (!_acrylicActive)
                {
                    DrawBorderOutline(graphics, 0.5f, 0.5f, _bounds.Width - 1f, _bounds.Height - 1f,
                        Scale(8, _dpi), _palette.FallbackBorder);
                }

                DrawInputContainer(graphics);
                DrawConfirmButton(graphics);
                DrawCancelButton(graphics);
            }
            finally
            {
                if (graphics != 0)
                {
                    GdipDeleteGraphics(graphics);
                }
                GdipDisposeImage(gpBitmap);
            }
        }

        private void DrawInputContainer(nint graphics)
        {
            float radius = Scale(6, _dpi);
            float x = _inputRect.Left + 0.5f;
            float y = _inputRect.Top + 0.5f;
            float w = _inputRect.Width - 1f;
            float h = _inputRect.Height - 1f;

            nint path = CreateRoundedRectPath(x, y, w, h, radius);
            if (path == 0)
            {
                return;
            }

            try
            {
                FillPathSolid(graphics, path, _palette.InputFill);

                if (_inputFocused || _invalidFlash > 0.01f)
                {
                    float barHeight = Math.Max(2f, Scale(2, _dpi));
                    uint barColor = _invalidFlash > 0.01f
                        ? LerpColor(_palette.Accent, _palette.ErrorAccent, _invalidFlash)
                        : _palette.Accent;
                    if (GdipSetClipPath(graphics, path, 0) == 0)
                    {
                        FillRectangleSolid(graphics, _inputRect.Left, _inputRect.Bottom - barHeight, _inputRect.Width, barHeight, barColor);
                        GdipResetClip(graphics);
                    }
                }
                else
                {
                    if (GdipSetClipPath(graphics, path, 0) == 0)
                    {
                        FillRectangleSolid(graphics, _inputRect.Left, _inputRect.Bottom - 1f, _inputRect.Width, 1f, _palette.InputBottomRest);
                        GdipResetClip(graphics);
                    }
                }

                DrawPathStroke(graphics, path, _palette.InputBorder, 1f);
            }
            finally
            {
                GdipDeletePath(path);
            }
        }

        private void DrawConfirmButton(nint graphics)
        {
            float radius = Scale(6, _dpi);
            float x = _confirmRect.Left + 0.5f;
            float y = _confirmRect.Top + 0.5f;
            float w = _confirmRect.Width - 1f;
            float h = _confirmRect.Height - 1f;

            nint path = CreateRoundedRectPath(x, y, w, h, radius);
            if (path == 0)
            {
                return;
            }

            try
            {
                if (_canConfirm)
                {
                    uint baseFill = LerpColor(_palette.Accent, _palette.AccentHover, _confirmHover);
                    baseFill = LerpColor(baseFill, _palette.AccentPressed, _confirmPress);
                    FillPathSolid(graphics, path, baseFill);
                    DrawPathStroke(graphics, path, LerpColor(0x14FFFFFFu, 0x00FFFFFFu, _confirmPress), 1f);
                }
                else
                {
                    FillPathSolid(graphics, path, _palette.DisabledFill);
                }

                float dip = 0.5f * _confirmPress;
                float cx = _confirmRect.Left + _confirmRect.Width * 0.5f;
                float cy = _confirmRect.Top + _confirmRect.Height * 0.5f + dip;
                float unit = Scale(12, _dpi);
                uint glyphColor = _canConfirm
                    ? LerpColor(_palette.AccentGlyph, _palette.AccentGlyphPressed, _confirmPress)
                    : _palette.DisabledGlyph;

                GpPointF* checkPoints = stackalloc GpPointF[3]
                {
                    new(cx - unit * 0.42f, cy + unit * 0.04f),
                    new(cx - unit * 0.10f, cy + unit * 0.34f),
                    new(cx + unit * 0.45f, cy - unit * 0.28f),
                };
                DrawPolyline(graphics, checkPoints, 3, glyphColor, Math.Max(1.5f, 1.65f * _dpi / 96f));

                if (_keyboardFocusVisible && _focusTarget == FocusTarget.Confirm)
                {
                    DrawFocusRing(graphics, _confirmRect, radius);
                }
            }
            finally
            {
                GdipDeletePath(path);
            }
        }

        private void DrawCancelButton(nint graphics)
        {
            float radius = Scale(6, _dpi);
            float x = _cancelRect.Left + 0.5f;
            float y = _cancelRect.Top + 0.5f;
            float w = _cancelRect.Width - 1f;
            float h = _cancelRect.Height - 1f;

            nint path = CreateRoundedRectPath(x, y, w, h, radius);
            if (path == 0)
            {
                return;
            }

            try
            {
                uint fill = LerpColor(_palette.GhostRest, _palette.GhostHover, _cancelHover);
                fill = LerpColor(fill, _palette.GhostPressed, _cancelPress);
                FillPathSolid(graphics, path, fill);
                DrawPathStroke(graphics, path, _palette.GhostBorder, 1f);

                float dip = 0.5f * _cancelPress;
                float cx = _cancelRect.Left + _cancelRect.Width * 0.5f;
                float cy = _cancelRect.Top + _cancelRect.Height * 0.5f + dip;
                float half = Scale(4, _dpi) + 0.5f;
                uint glyphColor = LerpColor(_palette.GhostGlyph, _palette.GhostGlyphPressed, _cancelPress);
                float strokeWidth = Math.Max(1.35f, 1.5f * _dpi / 96f);

                DrawLine(graphics, cx - half, cy - half, cx + half, cy + half, glyphColor, strokeWidth);
                DrawLine(graphics, cx + half, cy - half, cx - half, cy + half, glyphColor, strokeWidth);

                if (_keyboardFocusVisible && _focusTarget == FocusTarget.Cancel)
                {
                    DrawFocusRing(graphics, _cancelRect, radius);
                }
            }
            finally
            {
                GdipDeletePath(path);
            }
        }

        private void DrawFocusRing(nint graphics, Win32.Rect bounds, float radius)
        {
            nint focusPath = CreateRoundedRectPath(bounds.Left - 1.5f, bounds.Top - 1.5f,
                bounds.Width + 3f, bounds.Height + 3f, radius + 1.5f);
            if (focusPath == 0)
            {
                return;
            }
            try { DrawPathStroke(graphics, focusPath, _palette.FocusRing, 1.5f); }
            finally { GdipDeletePath(focusPath); }
        }

        private static void DrawBorderOutline(nint graphics, float x, float y, float width, float height, float radius, uint color)
        {
            nint path = CreateRoundedRectPath(x, y, width, height, radius);
            if (path == 0)
            {
                return;
            }
            try { DrawPathStroke(graphics, path, color, 1f); }
            finally { GdipDeletePath(path); }
        }

        private static nint CreateRoundedRectPath(float x, float y, float width, float height, float radius)
        {
            float r = Math.Min(radius, Math.Min(width, height) * 0.5f);
            if (GdipCreatePath(0, out nint path) != 0)
            {
                return 0;
            }

            if (r <= 0.25f)
            {
                GdipAddPathRectangle(path, x, y, width, height);
                return path;
            }

            float d = 2f * r;
            GdipAddPathArc(path, x, y, d, d, 180f, 90f);
            GdipAddPathArc(path, x + width - d, y, d, d, 270f, 90f);
            GdipAddPathArc(path, x + width - d, y + height - d, d, d, 0f, 90f);
            GdipAddPathArc(path, x, y + height - d, d, d, 90f, 90f);
            GdipClosePathFigure(path);
            return path;
        }

        private static void FillPathSolid(nint graphics, nint path, uint color)
        {
            if (GdipCreateSolidFill(color, out nint brush) != 0)
            {
                return;
            }
            try { GdipFillPath(graphics, brush, path); }
            finally { GdipDeleteBrush(brush); }
        }

        private static void FillRectangleSolid(nint graphics, float x, float y, float width, float height, uint color)
        {
            if (GdipCreateSolidFill(color, out nint brush) != 0)
            {
                return;
            }
            try { GdipFillRectangle(graphics, brush, x, y, width, height); }
            finally { GdipDeleteBrush(brush); }
        }

        private static void DrawPathStroke(nint graphics, nint path, uint color, float width)
        {
            if (GdipCreatePen1(color, width, 2, out nint pen) != 0)
            {
                return;
            }
            try { GdipDrawPath(graphics, pen, path); }
            finally { GdipDeletePen(pen); }
        }

        private static void DrawLine(nint graphics, float x1, float y1, float x2, float y2, uint color, float width)
        {
            if (GdipCreatePen1(color, width, 2, out nint pen) != 0)
            {
                return;
            }
            try
            {
                GdipSetPenLineCap197819(pen, 2, 2, 2);
                GdipDrawLine(graphics, pen, x1, y1, x2, y2);
            }
            finally { GdipDeletePen(pen); }
        }

        private static void DrawPolyline(nint graphics, GpPointF* points, int count, uint color, float width)
        {
            if (GdipCreatePen1(color, width, 2, out nint pen) != 0)
            {
                return;
            }
            try
            {
                GdipSetPenLineCap197819(pen, 2, 2, 2);
                GdipSetPenLineJoin(pen, 2);
                GdipDrawLines(graphics, pen, points, count);
            }
            finally { GdipDeletePen(pen); }
        }

        private string ReadEditTitle()
        {
            if (_edit == 0)
            {
                return string.Empty;
            }
            char* buffer = stackalloc char[_maxLength + 1];
            int length = GetWindowText(_edit, buffer, _maxLength + 1);
            return new string(new ReadOnlySpan<char>(buffer, length).Trim());
        }

        private string TrimTitle(string initial)
        {
            string trimmed = initial.Trim();
            return trimmed.Length <= _maxLength ? trimmed : trimmed[.._maxLength];
        }

        private static nint CreateUiFont(uint dpi)
        {
            var metrics = new NonClientMetrics { Size = (uint)sizeof(NonClientMetrics) };
            if (SystemParametersInfoForDpi(0x0029, metrics.Size, ref metrics, 0, dpi) != 0)
            {
                var font = metrics.MessageFont;
                font.Height = -Scale(14, dpi);
                font.Weight = 400;
                font.Quality = 5; // CLEARTYPE_QUALITY
                nint created = CreateFontIndirect(in font);
                if (created != 0)
                {
                    return created;
                }
            }
            return Win32.CreateFont(-Scale(14, dpi), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        }

        private static int MeasureFontHeight(nint font, uint dpi)
        {
            nint dc = Win32.CreateCompatibleDc(0);
            if (dc != 0)
            {
                nint previous = font != 0 ? Win32.SelectObject(dc, font) : 0;
                try
                {
                    if (GetTextMetrics(dc, out var textMetrics) != 0 && textMetrics.Height > 0)
                    {
                        return textMetrics.Height;
                    }
                }
                finally
                {
                    if (previous != 0)
                    {
                        Win32.SelectObject(dc, previous);
                    }
                    Win32.DeleteDc(dc);
                }
            }
            return Scale(19, dpi);
        }

        private static bool ReadAnimationsEnabled() =>
            SystemParametersInfo(0x1042, 0, out int enabled, 0) == 0 || enabled != 0;

        private static Win32.Point ClientPoint(nint lp) =>
            new(unchecked((short)(lp & 0xFFFF)), unchecked((short)((lp >> 16) & 0xFFFF)));

        private static bool Contains(Win32.Rect rect, Win32.Point point) =>
            point.X >= rect.Left && point.X < rect.Right && point.Y >= rect.Top && point.Y < rect.Bottom;

        private static Win32.Rect Inflate(Win32.Rect rect, int padding) =>
            new(rect.Left - padding, rect.Top - padding, rect.Width + 2 * padding, rect.Height + 2 * padding);

        public void Dispose()
        {
            if (_tooltip != 0)
            {
                Win32.DestroyWindow(_tooltip);
                _tooltip = 0;
            }
            if (_editHost != 0)
            {
                ActiveEditHosts.Remove(_editHost);
            }
            if (_popup != 0)
            {
                if (_timerRunning)
                {
                    Win32.KillTimer(_popup, AnimTimerId);
                    _timerRunning = false;
                }
                ActivePopovers.Remove(_popup);
                Win32.DestroyWindow(_popup);
                _popup = 0;
                _editHost = 0;
                _edit = 0;
            }

            _buffer.Dispose();
            if (_font != 0)
            {
                Win32.DeleteObject(_font);
            }
            if (_inputBrush != 0)
            {
                Win32.DeleteObject(_inputBrush);
            }
            if (_gdipToken != 0)
            {
                GdiplusShutdown(_gdipToken);
            }
        }
    }

    private enum HitTarget { None, Confirm, Cancel }

    private enum FocusTarget { Input, Confirm, Cancel }

    internal readonly record struct DialogPalette(
        uint FallbackSurface,
        uint FallbackBorder,
        uint InputFill,
        uint InputColorRef,
        uint TextColorRef,
        uint InputBorder,
        uint InputBottomRest,
        uint Accent,
        uint AccentHover,
        uint AccentPressed,
        uint AccentGlyph,
        uint AccentGlyphPressed,
        uint DisabledFill,
        uint DisabledGlyph,
        uint GhostRest,
        uint GhostHover,
        uint GhostPressed,
        uint GhostBorder,
        uint GhostGlyph,
        uint GhostGlyphPressed,
        uint FocusRing,
        uint ErrorAccent);

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins(int left, int right, int top, int bottom)
    {
        public int Left = left;
        public int Right = right;
        public int Top = top;
        public int Bottom = bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, CharSet, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        public fixed char FaceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NonClientMetrics
    {
        public uint Size;
        public int BorderWidth, ScrollWidth, ScrollHeight, CaptionWidth, CaptionHeight;
        public LogFont CaptionFont;
        public int SmCaptionWidth, SmCaptionHeight;
        public LogFont SmCaptionFont;
        public int MenuWidth, MenuHeight;
        public LogFont MenuFont, StatusFont, MessageFont;
        public int PaddedBorderWidth;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextMetrics
    {
        public int Height, Ascent, Descent, InternalLeading, ExternalLeading, AveCharWidth, MaxCharWidth, Weight, Overhang;
        public int DigitizedAspectX, DigitizedAspectY;
        public ushort FirstChar, LastChar, DefaultChar, BreakChar;
        public byte Italic, Underlined, StruckOut, PitchAndFamily, CharSet;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouseEventInfo
    {
        public uint Size, Flags;
        public nint Window;
        public uint HoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ToolInfo
    {
        public uint Size, Flags;
        public nint Window;
        public nuint Id;
        public Win32.Rect Bounds;
        public nint Instance;
        public char* Text;
        public nint Data;
        public nint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiplusStartupInput
    {
        public uint GdiplusVersion;
        public nint DebugEventCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpPointF(float x, float y)
    {
        public float X = x;
        public float Y = y;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmExtendFrameIntoClientArea(nint hwnd, in Margins margins);

    [LibraryImport("user32.dll")]
    private static partial nint SetFocus(nint hwnd);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
    private static partial int GetWindowText(nint hwnd, char* text, int maxCount);

    [LibraryImport("user32.dll")]
    private static partial int TrackMouseEvent(ref TrackMouseEventInfo info);

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static partial int SystemParametersInfo(uint action, uint param, out int value, uint winIni);

    [LibraryImport("user32.dll")]
    private static partial int SystemParametersInfoForDpi(uint action, uint param, ref NonClientMetrics metrics, uint winIni, uint dpi);

    [LibraryImport("gdi32.dll", EntryPoint = "CreateFontIndirectW")]
    private static partial nint CreateFontIndirect(in LogFont font);

    [LibraryImport("gdi32.dll", EntryPoint = "GetTextMetricsW")]
    private static partial int GetTextMetrics(nint dc, out TextMetrics metrics);

    [LibraryImport("gdi32.dll")]
    private static partial uint SetBkColor(nint dc, uint color);

    [LibraryImport("gdi32.dll")]
    private static partial int BitBlt(nint destDc, int x, int y, int width, int height, nint srcDc, int xSrc, int ySrc, uint rop);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdiplusStartup(out nuint token, in GdiplusStartupInput input, nint output);

    [LibraryImport("gdiplus.dll")]
    private static partial void GdiplusShutdown(nuint token);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, nint scan0, out nint bitmap);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDisposeImage(nint image);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipGetImageGraphicsContext(nint image, out nint graphics);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDeleteGraphics(nint graphics);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipGraphicsClear(nint graphics, uint color);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetSmoothingMode(nint graphics, int smoothingMode);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetPixelOffsetMode(nint graphics, int pixelOffsetMode);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipCreatePath(int brushMode, out nint path);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDeletePath(nint path);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipAddPathRectangle(nint path, float x, float y, float width, float height);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipAddPathArc(nint path, float x, float y, float width, float height, float startAngle, float sweepAngle);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipClosePathFigure(nint path);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetClipPath(nint graphics, nint path, int combineMode);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipResetClip(nint graphics);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipCreateSolidFill(uint color, out nint brush);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDeleteBrush(nint brush);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipFillPath(nint graphics, nint brush, nint path);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipFillRectangle(nint graphics, nint brush, float x, float y, float width, float height);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipCreatePen1(uint color, float width, int unit, out nint pen);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDeletePen(nint pen);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetPenLineCap197819(nint pen, int startCap, int endCap, int dashCap);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipSetPenLineJoin(nint pen, int lineJoin);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDrawPath(nint graphics, nint pen, nint path);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDrawLine(nint graphics, nint pen, float x1, float y1, float x2, float y2);

    [LibraryImport("gdiplus.dll")]
    private static partial int GdipDrawLines(nint graphics, nint pen, GpPointF* points, int count);
}
