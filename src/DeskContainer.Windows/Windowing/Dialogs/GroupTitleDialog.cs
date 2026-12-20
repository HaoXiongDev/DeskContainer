using System.ComponentModel;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Win32;
using Windows.Foundation;
using Windows.UI;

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

    public const int MaximumLength = 128;

    public static string? Show(string initialTitle, bool light, Win32.Rect? anchor = null)
        => Show(initialTitle, light, anchor, "重命名分组", null);

    public static string? Show(string initialTitle, bool light, Win32.Rect? anchor, string title, string? placeholder)
    {
        DesktopRendering.Initialize();
        Win32.GetCursorPos(out var cursor);
        var point = anchor is { } rect
            ? new Win32.Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2)
            : cursor;
        var monitor = DesktopCoordinates.GetMonitorAtPoint(point) ?? DesktopCoordinates.GetMonitorAtCursor();
        uint dpi = monitor?.Dpi ?? 96u;
        var workArea = monitor?.WorkArea ?? new Win32.Rect(0, 0,
            Math.Max(800, Win32.GetSystemMetrics(0)),
            Math.Max(600, Win32.GetSystemMetrics(1)));
        var bounds = ComputeBounds(anchor, cursor, workArea, dpi);
        var palette = CreatePalette(light, ReadSystemAccentPalette());

        using var state = new PopoverState(initialTitle, light, dpi, bounds, palette, title, placeholder, MaximumLength);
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
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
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

    private sealed class PopoverState : IDisposable
    {
        private readonly bool _light;
        private readonly uint _dpi;
        private readonly Win32.Rect _bounds;
        private readonly DialogPalette _palette;
        private readonly string _windowTitle;
        private readonly string? _placeholder;
        private readonly int _maxLength;
        private readonly bool _animationsEnabled;
        private readonly nint _inputBrush;
        private readonly nint _font;
        private readonly CanvasRenderTarget _renderTarget;
        private readonly CanvasStrokeStyle _roundStroke;
        private readonly DibBuffer _buffer;
        private readonly Win32.Rect _inputRect;
        private readonly Win32.Rect _confirmRect;
        private readonly Win32.Rect _cancelRect;
        private readonly nint _arrowCursor;
        private readonly nint _ibeamCursor;

        private NativeWindow? _popup;
        private NativeWindow? _editHost;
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
            string windowTitle, string? placeholder, int maxLength)
        {
            _light = light;
            _dpi = dpi;
            _bounds = bounds;
            _palette = palette;
            _windowTitle = windowTitle;
            _placeholder = placeholder;
            _maxLength = maxLength;
            Title = TrimTitle(initialTitle);
            _canConfirm = !string.IsNullOrWhiteSpace(Title);
            _animationsEnabled = DesktopAppearance.ClientAnimationsEnabled;
            _arrowCursor = Win32.LoadCursor(0, 32512);
            _ibeamCursor = Win32.LoadCursor(0, 32513);

            _inputBrush = Win32.CreateSolidBrush(_palette.InputColorRef);
            _font = CreateUiFont(dpi);
            _renderTarget = new CanvasRenderTarget(DesktopRendering.Context.Device, bounds.Width, bounds.Height, 96);
            _roundStroke = new CanvasStrokeStyle
            {
                StartCap = CanvasCapStyle.Round,
                EndCap = CanvasCapStyle.Round,
                LineJoin = CanvasLineJoin.Round,
            };
            _buffer = new DibBuffer(bounds.Width, bounds.Height);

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
        public Exception? Failure { get; private set; }

        public void ShowAndRun()
        {
            DesktopAppearance.SyncSystemMenuTheme();
            const uint popupStyle = 0x82040000u; // WS_POPUP | WS_CLIPCHILDREN | WS_THICKFRAME
            const uint popupExStyle = 0x00000088u; // WS_EX_TOOLWINDOW | WS_EX_TOPMOST
            _popup = new NativeWindow(_windowTitle, popupStyle, popupExStyle, _bounds, 0,
                HandlePopoverMessage, ReportFailure);

            ConfigureWindowBackdrop(_popup.Handle);
            CreateEditorControls(_popup.Handle);
            CreateTooltips(_popup.Handle);

            Win32.ShowWindow(_popup.Handle, 5); // SW_SHOW
            Win32.SetForegroundWindow(_popup.Handle);
            SetFocus(_edit);
            _readyForDeactivate = true;
            Win32.InvalidateRect(_popup.Handle, 0, 0);
            Win32.UpdateWindow(_popup.Handle);

            RunModalLoop();
        }

        private void ReportFailure(Exception error)
        {
            Failure ??= error;
            Finish(confirmed: false);
        }

        private void ConfigureWindowBackdrop(nint popup)
        {
            uint darkMode = _light ? 0u : 1u;
            Win32.DwmSetWindowAttribute(popup, 20, in darkMode, sizeof(uint)); // DWMWA_USE_IMMERSIVE_DARK_MODE

            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                uint cornerPreference = 2u; // DWMWCP_ROUND
                Win32.DwmSetWindowAttribute(popup, 33, in cornerPreference, sizeof(uint)); // DWMWA_WINDOW_CORNER_PREFERENCE
            }

            if (IsTransparencyEnabled() && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
            {
                uint transientAcrylic = 3u; // DWMSBT_TRANSIENTWINDOW
                if (Win32.DwmSetWindowAttribute(popup, 38, in transientAcrylic, sizeof(uint)) >= 0)
                {
                    var fullFrame = new Margins(-1, -1, -1, -1);
                    if (DwmExtendFrameIntoClientArea(popup, in fullFrame) >= 0)
                    {
                        _acrylicActive = true;
                    }
                }
            }

            if (!_acrylicActive)
            {
                var shadowMargin = new Margins(0, 0, 0, 1);
                DwmExtendFrameIntoClientArea(popup, in shadowMargin);
            }

            const uint frameChangedFlags = 0x0027; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_FRAMECHANGED
            Win32.SetWindowPos(popup, 0, 0, 0, 0, 0, frameChangedFlags);
        }

        private void CreateEditorControls(nint popup)
        {
            nint instance = Win32.GetModuleHandle(null);
            int textHeight = MeasureFontHeight(_font, _dpi);
            int horizontalPadding = Scale(11, _dpi);
            int focusBarHeight = Math.Max(2, Scale(2, _dpi));
            int availableHeight = Math.Max(textHeight, _inputRect.Height - focusBarHeight - 1);
            int editY = _inputRect.Top + 1 + Math.Max(0, (availableHeight - textHeight) / 2);
            int editX = _inputRect.Left + horizontalPadding;
            int editWidth = Math.Max(20, _inputRect.Width - 2 * horizontalPadding);

            uint hostExStyle = _acrylicActive ? 0x00080000u : 0u; // WS_EX_LAYERED keeps child EDIT opaque over Acrylic
            _editHost = new NativeWindow("", 0x52000000u, hostExStyle,
                new Win32.Rect(editX, editY, editWidth, textHeight), popup, HandleEditHostMessage, ReportFailure);

            if (_acrylicActive)
            {
                SetLayeredWindowAttributes(_editHost.Handle, 0, 255, 2); // LWA_ALPHA
            }

            _edit = Win32.CreateWindowEx(0, "EDIT", "", 0x50000080u,
                0, 0, editWidth, textHeight, _editHost.Handle, EditId, instance, 0);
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
            if (_placeholder is not null)
            {
                fixed (char* text = _placeholder)
                {
                    Win32.SendMessage(_edit, 0x1501, 1, (nint)text); // EM_SETCUEBANNER (show while focused)
                }
            }
            if (!_light)
            {
                DesktopAppearance.AllowWindowDarkMode(_edit, true);
                SetWindowTheme(_edit, "DarkMode_Explorer", null);
            }
            Win32.SetWindowText(_edit, Title);
            Win32.SendMessage(_edit, 0x00B1, 0, -1); // EM_SETSEL
        }

        private void CreateTooltips(nint popup)
        {
            Win32.InitializeToolTipControls();
            _tooltip = Win32.CreateWindowEx(0x00000008u, "tooltips_class32", "", 0x80000003u,
                unchecked((int)0x80000000), unchecked((int)0x80000000),
                unchecked((int)0x80000000), unchecked((int)0x80000000),
                popup, 0, Win32.GetModuleHandle(null), 0);
            if (_tooltip == 0)
            {
                return;
            }
            if (!_light)
            {
                DesktopAppearance.AllowWindowDarkMode(_tooltip, true);
                SetWindowTheme(_tooltip, "DarkMode_Explorer", null);
            }

            Win32.SendMessage(_tooltip, 0x0418, 0, Scale(260, _dpi)); // TTM_SETMAXTIPWIDTH
            RegisterToolTip(popup, 1, _confirmRect, "保存 (Enter)");
            RegisterToolTip(popup, 2, _cancelRect, "取消 (Esc)");
        }

        private void RegisterToolTip(nint popup, nuint id, Win32.Rect bounds, string text)
        {
            fixed (char* tipText = text)
            {
                var info = new ToolInfo
                {
                    Size = (uint)sizeof(ToolInfo),
                    Flags = 0x0010, // TTF_SUBCLASS
                    Window = popup,
                    Id = id,
                    Bounds = bounds,
                    Text = tipText,
                };
                Win32.SendMessage(_tooltip, 0x0432, 0, (nint)(&info)); // TTM_ADDTOOLW
            }
        }

        private void RunModalLoop()
        {
            nint popup = _popup!.Handle;
            nint editHost = _editHost!.Handle;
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
                    return;
                }

                bool fromDialog = message.Hwnd == popup || message.Hwnd == editHost || message.Hwnd == _edit;
                if (fromDialog && (message.Id == WmKeyDown || message.Id == WmSysKeyDown))
                {
                    bool imeComposing = message.Hwnd == _edit && HasImeComposition(_edit);
                    if (!imeComposing)
                    {
                        switch (message.WParam)
                        {
                            case VkEscape:
                                Finish(confirmed: false);
                                continue;
                            case VkReturn:
                                if (_focusTarget == FocusTarget.Cancel)
                                {
                                    Finish(confirmed: false);
                                }
                                else
                                {
                                    TryCommit();
                                }
                                continue;
                            case VkTab:
                                CycleFocus(reverse: GetKeyState((int)VkShift) < 0);
                                continue;
                            case VkSpace when _focusTarget != FocusTarget.Input:
                                if (_focusTarget == FocusTarget.Confirm)
                                {
                                    TryCommit();
                                }
                                else
                                {
                                    Finish(confirmed: false);
                                }
                                continue;
                        }
                    }
                }

                Win32.TranslateMessage(in message);
                Win32.DispatchMessage(in message);
            }
        }

        private nint? HandleEditHostMessage(uint message, nuint wp, nint lp)
        {
            switch (message)
            {
                case 0x0014: // WM_ERASEBKGND
                    if (_editHost is not null && Win32.GetClientRect(_editHost.Handle, out var rect) != 0)
                    {
                        Win32.FillRect((nint)wp, in rect, _inputBrush);
                    }
                    return 1;
                case 0x0133: // WM_CTLCOLOREDIT
                    Win32.SetTextColor((nint)wp, _palette.TextColorRef);
                    SetBkColor((nint)wp, _palette.InputColorRef);
                    return _inputBrush;
                case WmCommand when (ushort)wp == EditId:
                    uint code = (ushort)(wp >> 16);
                    if (code == EnChange)
                    {
                        bool valid = ReadEditTitle().Length > 0;
                        if (valid != _canConfirm)
                        {
                            _canConfirm = valid;
                            InvalidatePopup();
                        }
                    }
                    else if (code == EnSetFocus)
                    {
                        _inputFocused = true;
                        _focusTarget = FocusTarget.Input;
                        InvalidatePopup();
                    }
                    else if (code == EnKillFocus)
                    {
                        _inputFocused = false;
                        InvalidatePopup();
                    }
                    return 0;
                default:
                    return null;
            }
        }

        private nint? HandlePopoverMessage(uint message, nuint wp, nint lp)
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
                    if ((ushort)lp == 1 && _popup is not null)
                    {
                        Win32.GetCursorPos(out var cursor);
                        Win32.ScreenToClient(_popup.Handle, ref cursor);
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
                        InvalidatePopup();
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
            if (!_trackingLeave && _popup is not null)
            {
                var track = new TrackMouseEventInfo
                {
                    Size = (uint)sizeof(TrackMouseEventInfo),
                    Flags = 0x00000002, // TME_LEAVE
                    Window = _popup.Handle,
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
                    InvalidatePopup();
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
            if (hit != HitTarget.None && _popup is not null)
            {
                _pressedTarget = hit;
                Win32.SetCapture(_popup.Handle);
                StartAnimationIfNeeded();
                InvalidatePopup();
                return;
            }

            if (Contains(_inputRect, point))
            {
                _focusTarget = FocusTarget.Input;
                SetFocus(_edit);
                InvalidatePopup();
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
            if (_popup is not null && Win32.GetCapture() == _popup.Handle)
            {
                Win32.ReleaseCapture();
            }

            var releasedOn = HitTestButtons(point, padding: Scale(8, _dpi));
            SetHoverTarget(HitTestButtons(point, padding: 0));
            StartAnimationIfNeeded();
            InvalidatePopup();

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
            InvalidatePopup();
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
            if (_popup is null)
            {
                return;
            }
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

            SetFocus(_focusTarget == FocusTarget.Input ? _edit : _popup.Handle);
            InvalidatePopup();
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
                InvalidatePopup();
                return;
            }

            Title = current;
            Finish(confirmed: true);
        }

        private void Finish(bool confirmed)
        {
            if (_done)
            {
                return;
            }
            _done = true;
            Confirmed = confirmed;
            if (_timerRunning && _popup is not null)
            {
                Win32.KillTimer(_popup.Handle, AnimTimerId);
                _timerRunning = false;
            }
            if (_popup is not null)
            {
                Win32.PostMessage(_popup.Handle, 0, 0, 0);
            }
        }

        private void InvalidatePopup()
        {
            if (_popup is not null)
            {
                Win32.InvalidateRect(_popup.Handle, 0, 0);
            }
        }

        private (float ConfirmHover, float ConfirmPress, float CancelHover, float CancelPress) Targets()
        {
            int pressPadding = Scale(8, _dpi);
            bool pressedInside = _pressedTarget != HitTarget.None &&
                HitTestButtons(_lastMousePoint, pressPadding) == _pressedTarget;
            return (
                _canConfirm && (_hoverTarget == HitTarget.Confirm || (_pressedTarget == HitTarget.Confirm && pressedInside)) ? 1f : 0f,
                _canConfirm && _pressedTarget == HitTarget.Confirm && pressedInside ? 1f : 0f,
                _hoverTarget == HitTarget.Cancel || (_pressedTarget == HitTarget.Cancel && pressedInside) ? 1f : 0f,
                _pressedTarget == HitTarget.Cancel && pressedInside ? 1f : 0f);
        }

        private void ApplyTargetsImmediately()
        {
            (_confirmHover, _confirmPress, _cancelHover, _cancelPress) = Targets();
            _invalidFlash = 0f;
        }

        private void StartAnimationIfNeeded()
        {
            if (!_animationsEnabled)
            {
                ApplyTargetsImmediately();
                return;
            }
            if (_timerRunning || _popup is null)
            {
                return;
            }
            _lastTickMs = Environment.TickCount64;
            _timerRunning = Win32.SetTimer(_popup.Handle, AnimTimerId, 16, 0) != 0;
        }

        private void TickAnimation()
        {
            long now = Environment.TickCount64;
            float dt = Math.Clamp((now - _lastTickMs) / 1000f, 0.001f, 0.05f);
            _lastTickMs = now;

            var (targetConfirmHover, targetConfirmPress, targetCancelHover, targetCancelPress) = Targets();
            bool moving = false;
            moving |= Approach(ref _confirmHover, targetConfirmHover, dt, 22f);
            moving |= Approach(ref _confirmPress, targetConfirmPress, dt, 34f);
            moving |= Approach(ref _cancelHover, targetCancelHover, dt, 22f);
            moving |= Approach(ref _cancelPress, targetCancelPress, dt, 34f);
            moving |= Approach(ref _invalidFlash, 0f, dt, 5.5f);

            InvalidatePopup();
            if (!moving && _timerRunning && _popup is not null)
            {
                Win32.KillTimer(_popup.Handle, AnimTimerId);
                _timerRunning = false;
            }
        }

        private static bool Approach(ref float current, float target, float dt, float speed)
        {
            float factor = 1f - MathF.Exp(-dt * speed);
            current += (target - current) * factor;
            if (Math.Abs(target - current) <= 0.005f)
            {
                current = target;
                return false;
            }
            return true;
        }

        private void PaintPopover()
        {
            if (_popup is null)
            {
                return;
            }
            nint paintDc = Win32.BeginPaint(_popup.Handle, out var paint);
            try
            {
                RenderSurface();
                _buffer.CopyFrom(_renderTarget.GetPixelBytes());
                Win32.GdiFlush();
                BitBlt(paintDc, 0, 0, _bounds.Width, _bounds.Height, _buffer.Dc, 0, 0, 0x00CC0020u); // SRCCOPY
            }
            finally
            {
                Win32.EndPaint(_popup.Handle, in paint);
            }
        }

        private void RenderSurface()
        {
            using var drawing = _renderTarget.CreateDrawingSession();
            drawing.Antialiasing = CanvasAntialiasing.Antialiased;
            drawing.Clear(_acrylicActive ? Color.FromArgb(0, 0, 0, 0) : CompositionInk.ColorOf(_palette.FallbackSurface));

            if (!_acrylicActive)
            {
                float outerRadius = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? Scale(8, _dpi) : 0f;
                drawing.DrawRoundedRectangle(new Rect(0.5, 0.5, _bounds.Width - 1, _bounds.Height - 1),
                    outerRadius, outerRadius, CompositionInk.ColorOf(_palette.FallbackBorder), 1f);
            }

            DrawInputContainer(drawing);
            DrawConfirmButton(drawing);
            DrawCancelButton(drawing);
        }

        private void DrawInputContainer(CanvasDrawingSession drawing)
        {
            float radius = Scale(6, _dpi);
            var rect = new Rect(_inputRect.Left + 0.5, _inputRect.Top + 0.5, _inputRect.Width - 1, _inputRect.Height - 1);
            drawing.FillRoundedRectangle(rect, radius, radius, CompositionInk.ColorOf(_palette.InputFill));

            using (var clipGeometry = CanvasGeometry.CreateRoundedRectangle(DesktopRendering.Context.Device, rect, radius, radius))
            using (drawing.CreateLayer(1f, clipGeometry))
            {
                if (_inputFocused || _invalidFlash > 0.01f)
                {
                    float barHeight = Math.Max(2f, Scale(2, _dpi));
                    uint barColor = _invalidFlash > 0.01f
                        ? LerpColor(_palette.Accent, _palette.ErrorAccent, _invalidFlash)
                        : _palette.Accent;
                    drawing.FillRectangle(_inputRect.Left, _inputRect.Bottom - barHeight, _inputRect.Width, barHeight,
                        CompositionInk.ColorOf(barColor));
                }
                else
                {
                    drawing.FillRectangle(_inputRect.Left, _inputRect.Bottom - 1f, _inputRect.Width, 1f,
                        CompositionInk.ColorOf(_palette.InputBottomRest));
                }
            }

            drawing.DrawRoundedRectangle(rect, radius, radius, CompositionInk.ColorOf(_palette.InputBorder), 1f);
        }

        private void DrawConfirmButton(CanvasDrawingSession drawing)
        {
            float radius = Scale(6, _dpi);
            var rect = new Rect(_confirmRect.Left + 0.5, _confirmRect.Top + 0.5, _confirmRect.Width - 1, _confirmRect.Height - 1);

            if (_canConfirm)
            {
                uint baseFill = LerpColor(_palette.Accent, _palette.AccentHover, _confirmHover);
                baseFill = LerpColor(baseFill, _palette.AccentPressed, _confirmPress);
                drawing.FillRoundedRectangle(rect, radius, radius, CompositionInk.ColorOf(baseFill));
                drawing.DrawRoundedRectangle(rect, radius, radius,
                    CompositionInk.ColorOf(LerpColor(0x14FFFFFFu, 0x00FFFFFFu, _confirmPress)), 1f);
            }
            else
            {
                drawing.FillRoundedRectangle(rect, radius, radius, CompositionInk.ColorOf(_palette.DisabledFill));
            }

            float dip = 0.5f * _confirmPress;
            float cx = _confirmRect.Left + _confirmRect.Width * 0.5f;
            float cy = _confirmRect.Top + _confirmRect.Height * 0.5f + dip;
            float unit = Scale(12, _dpi);
            var glyphColor = CompositionInk.ColorOf(_canConfirm
                ? LerpColor(_palette.AccentGlyph, _palette.AccentGlyphPressed, _confirmPress)
                : _palette.DisabledGlyph);
            float strokeWidth = Math.Max(1.5f, 1.65f * _dpi / 96f);

            using var builder = new CanvasPathBuilder(DesktopRendering.Context.Device);
            builder.BeginFigure(new Vector2(cx - unit * 0.42f, cy + unit * 0.04f));
            builder.AddLine(new Vector2(cx - unit * 0.10f, cy + unit * 0.34f));
            builder.AddLine(new Vector2(cx + unit * 0.45f, cy - unit * 0.28f));
            builder.EndFigure(CanvasFigureLoop.Open);
            using var geometry = CanvasGeometry.CreatePath(builder);
            drawing.DrawGeometry(geometry, glyphColor, strokeWidth, _roundStroke);

            if (_keyboardFocusVisible && _focusTarget == FocusTarget.Confirm)
            {
                DrawFocusRing(drawing, _confirmRect, radius);
            }
        }

        private void DrawCancelButton(CanvasDrawingSession drawing)
        {
            float radius = Scale(6, _dpi);
            var rect = new Rect(_cancelRect.Left + 0.5, _cancelRect.Top + 0.5, _cancelRect.Width - 1, _cancelRect.Height - 1);

            uint fill = LerpColor(_palette.GhostRest, _palette.GhostHover, _cancelHover);
            fill = LerpColor(fill, _palette.GhostPressed, _cancelPress);
            drawing.FillRoundedRectangle(rect, radius, radius, CompositionInk.ColorOf(fill));
            drawing.DrawRoundedRectangle(rect, radius, radius, CompositionInk.ColorOf(_palette.GhostBorder), 1f);

            float dip = 0.5f * _cancelPress;
            float cx = _cancelRect.Left + _cancelRect.Width * 0.5f;
            float cy = _cancelRect.Top + _cancelRect.Height * 0.5f + dip;
            float half = Scale(4, _dpi) + 0.5f;
            var glyphColor = CompositionInk.ColorOf(LerpColor(_palette.GhostGlyph, _palette.GhostGlyphPressed, _cancelPress));
            float strokeWidth = Math.Max(1.35f, 1.5f * _dpi / 96f);

            drawing.DrawLine(cx - half, cy - half, cx + half, cy + half, glyphColor, strokeWidth, _roundStroke);
            drawing.DrawLine(cx + half, cy - half, cx - half, cy + half, glyphColor, strokeWidth, _roundStroke);

            if (_keyboardFocusVisible && _focusTarget == FocusTarget.Cancel)
            {
                DrawFocusRing(drawing, _cancelRect, radius);
            }
        }

        private void DrawFocusRing(CanvasDrawingSession drawing, Win32.Rect bounds, float radius) =>
            drawing.DrawRoundedRectangle(
                new Rect(bounds.Left - 1.5, bounds.Top - 1.5, bounds.Width + 3, bounds.Height + 3),
                radius + 1.5f, radius + 1.5f, CompositionInk.ColorOf(_palette.FocusRing), 1.5f);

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

        private static bool HasImeComposition(nint edit)
        {
            nint context = ImmGetContext(edit);
            if (context == 0)
            {
                return false;
            }
            try { return ImmGetCompositionString(context, 8, 0, 0) > 0; }
            finally { ImmReleaseContext(edit, context); }
        }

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
            if (_editHost is not null)
            {
                _editHost.Dispose();
                _editHost = null;
                _edit = 0;
            }
            if (_popup is not null)
            {
                if (_timerRunning)
                {
                    Win32.KillTimer(_popup.Handle, AnimTimerId);
                    _timerRunning = false;
                }
                _popup.Dispose();
                _popup = null;
            }

            _buffer.Dispose();
            _roundStroke.Dispose();
            _renderTarget.Dispose();
            if (_font != 0)
            {
                Win32.DeleteObject(_font);
            }
            if (_inputBrush != 0)
            {
                Win32.DeleteObject(_inputBrush);
            }
        }
    }

    private sealed class DibBuffer : IDisposable
    {
        private readonly nint _previous;
        private readonly nint _bitmap;
        private readonly nint _bits;
        private readonly int _byteCount;

        public nint Dc { get; }

        public DibBuffer(int width, int height)
        {
            _byteCount = checked(width * height * 4);
            Dc = Win32.CreateCompatibleDc(0);
            if (Dc == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            var header = new DibHeader
            {
                Size = (uint)sizeof(DibHeader),
                Width = width,
                Height = -height,
                Planes = 1,
                Bits = 32,
            };
            _bitmap = CreateDibSection(Dc, in header, 0, out _bits, 0, 0);
            if (_bitmap == 0 || _bits == 0)
            {
                Win32.DeleteDc(Dc);
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            _previous = Win32.SelectObject(Dc, _bitmap);
        }

        public void CopyFrom(ReadOnlySpan<byte> bgraPixels) =>
            bgraPixels[.._byteCount].CopyTo(new Span<byte>((void*)_bits, _byteCount));

        public void Dispose()
        {
            if (_previous != 0 && _previous != -1)
            {
                Win32.SelectObject(Dc, _previous);
            }
            if (_bitmap != 0)
            {
                Win32.DeleteObject(_bitmap);
            }
            if (Dc != 0)
            {
                Win32.DeleteDc(Dc);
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
    private struct DibHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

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
    private struct ToolInfo
    {
        public uint Size;
        public uint Flags;
        public nint Window;
        public nuint Id;
        public Win32.Rect Bounds;
        public nint Instance;
        public char* Text;
        public nint Param;
        public nint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouseEventInfo
    {
        public uint Size;
        public uint Flags;
        public nint Window;
        public uint HoverTime;
    }

    [LibraryImport("user32.dll")] private static partial nint SetFocus(nint window);
    [LibraryImport("user32.dll")] private static partial short GetKeyState(int key);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
    private static partial int GetWindowText(nint window, char* text, int capacity);
    [LibraryImport("user32.dll")] private static partial int SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);
    [LibraryImport("user32.dll")] private static partial int TrackMouseEvent(ref TrackMouseEventInfo info);
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoForDpi")]
    private static partial int SystemParametersInfoForDpi(uint action, uint param, ref NonClientMetrics value, uint flags, uint dpi);
    [LibraryImport("gdi32.dll")] private static partial uint SetBkColor(nint dc, uint color);
    [LibraryImport("gdi32.dll", EntryPoint = "CreateDIBSection", SetLastError = true)]
    private static partial nint CreateDibSection(nint dc, in DibHeader header, uint usage, out nint pixels, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial int BitBlt(nint dst, int x, int y, int width, int height, nint src, int sx, int sy, uint op);
    [LibraryImport("gdi32.dll", EntryPoint = "CreateFontIndirectW")]
    private static partial nint CreateFontIndirect(in LogFont font);
    [LibraryImport("gdi32.dll", EntryPoint = "GetTextMetricsW")]
    private static partial int GetTextMetrics(nint dc, out TextMetrics metrics);
    [LibraryImport("dwmapi.dll")] private static partial int DwmExtendFrameIntoClientArea(nint window, in Margins margins);
    [LibraryImport("uxtheme.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetWindowTheme(nint window, string? application, string? classList);
    [LibraryImport("imm32.dll")] private static partial nint ImmGetContext(nint window);
    [LibraryImport("imm32.dll")] private static partial int ImmReleaseContext(nint window, nint context);
    [LibraryImport("imm32.dll", EntryPoint = "ImmGetCompositionStringW")]
    private static partial int ImmGetCompositionString(nint context, uint index, nint buffer, uint bytes);
}
