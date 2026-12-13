using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DeskContainer.Windows;

public static partial class GroupTitleDialog
{
    public const int MaximumLength = 128;

    public static string? Show(string initialTitle, bool light, Win32.Rect? anchor = null)
        => Show(initialTitle, light, anchor, "重命名分组", null);

    public static unsafe string? Show(string initialTitle, bool light, Win32.Rect? anchor, string title, string? placeholder)
    {
        Win32.GetCursorPos(out var cursor);
        var point = anchor is { } rect ? new Win32.Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2) : cursor;
        var monitor = DesktopCoordinates.GetMonitorAtPoint(point) ?? DesktopCoordinates.GetMonitorAtCursor();
        uint dpi = monitor?.Dpi ?? 96;
        var workArea = monitor?.WorkArea ?? new Win32.Rect(0, 0,
            Math.Max(800, Win32.GetSystemMetrics(0)), Math.Max(600, Win32.GetSystemMetrics(1)));
        var bounds = ComputeBounds(anchor, cursor, workArea, dpi);
        var palette = CreatePalette(light, ReadSystemAccentPalette());
        const int saveId = 1, cancelId = 2;
        nint edit = 0, saveButton = 0;
        bool ready = false, finished = false;
        string? result = null;
        nint brush = Win32.CreateSolidBrush(light ? 0x00F9F9F9u : 0x002B2B2Bu);
        nint editBrush = Win32.CreateSolidBrush(palette.InputColorRef);
        nint font = Win32.CreateFont(-Scale(14, dpi), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 0, 0, "Segoe UI");

        try
        {
            using var window = new NativeWindow(title, 0x80000000, 0x88, bounds, 0, Procedure,
                error => { System.Diagnostics.Debug.WriteLine(error); finished = true; });
            int margin = Scale(9, dpi), gap = Scale(6, dpi), buttonWidth = Scale(50, dpi);
            int controlHeight = bounds.Height - 2 * margin;
            int cancelX = bounds.Width - margin - buttonWidth;
            int saveX = cancelX - gap - buttonWidth;
            edit = CreateControl("EDIT", initialTitle, 0x50810080, 0, margin, saveX - 2 * margin, controlHeight);
            saveButton = CreateControl("BUTTON", "保存", 0x50010001, saveId, saveX, buttonWidth, controlHeight);
            nint cancelButton = CreateControl("BUTTON", "取消", 0x50010000, cancelId, cancelX, buttonWidth, controlHeight);
            nint CreateControl(string className, string text, uint style, int id, int x, int width, int height)
            {
                nint control = Win32.CreateWindowEx(0, className, text, style, x, margin, width, height,
                    window.Handle, id, Win32.GetModuleHandle(null), 0);
                if (control == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                if (font != 0) Win32.SendMessage(control, 0x0030, (nuint)font, 1);
                return control;
            }

            Win32.SetWindowPos(edit, 0, margin, margin, saveX - 2 * margin, controlHeight, 0x14);
            Win32.SendMessage(edit, 0x00C5, MaximumLength, 0); // EM_SETLIMITTEXT
            if (placeholder is not null)
            {
                fixed (char* text = placeholder)
                    Win32.SendMessage(edit, 0x1501, 0, (nint)text); // EM_SETCUEBANNER
            }
            if (!light)
            {
                SetWindowTheme(saveButton, "DarkMode_Explorer", null);
                SetWindowTheme(cancelButton, "DarkMode_Explorer", null);
            }
            EnableWindow(saveButton, string.IsNullOrWhiteSpace(initialTitle) ? 0 : 1);
            Win32.ShowWindow(window.Handle, 5);
            Win32.SetForegroundWindow(window.Handle);
            SetFocus(edit);
            Win32.SendMessage(edit, 0x00B1, 0, -1); // EM_SETSEL
            ready = true;

            while (!finished)
            {
                int status = Win32.GetMessage(out var message, 0, 0, 0);
                if (status < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                if (status == 0)
                {
                    Win32.PostQuitMessage((int)message.WParam);
                    return null;
                }

                bool fromDialog = message.Hwnd == window.Handle || message.Hwnd == edit ||
                    message.Hwnd == saveButton || message.Hwnd == cancelButton;
                if (fromDialog && message.Id == 0x0100 &&
                    (message.Hwnd != edit || !HasImeComposition(edit)))
                {
                    switch (message.WParam)
                    {
                        case 0x1B:
                            finished = true;
                            continue;
                        case 0x0D:
                            if (message.Hwnd == cancelButton) finished = true;
                            else Commit();
                            continue;
                        case 0x09:
                            bool reverse = Win32.GetKeyState(0x10) < 0;
                            nint next = message.Hwnd == edit ? (reverse ? cancelButton : saveButton)
                                : message.Hwnd == saveButton ? (reverse ? edit : cancelButton)
                                : reverse ? saveButton : edit;
                            if (!IsWindowEnabled(next)) next = reverse ? edit : cancelButton;
                            SetFocus(next);
                            continue;
                    }
                }

                Win32.TranslateMessage(in message);
                Win32.DispatchMessage(in message);
            }
            return result;
        }
        finally
        {
            if (brush != 0) Win32.DeleteObject(brush);
            if (editBrush != 0) Win32.DeleteObject(editBrush);
            if (font != 0) Win32.DeleteObject(font);
        }

        string ReadTitle()
        {
            char* buffer = stackalloc char[MaximumLength + 1];
            int length = GetWindowText(edit, buffer, MaximumLength + 1);
            return new string(new ReadOnlySpan<char>(buffer, length).Trim());
        }

        void Commit()
        {
            string text = ReadTitle();
            if (text.Length == 0) return;
            result = text;
            finished = true;
        }

        nint? Procedure(uint message, nuint wp, nint lp)
        {
            switch (message)
            {
                case 0x0010: // WM_CLOSE
                case 0x0006 when ready && (wp & 0xFFFF) == 0: // WM_ACTIVATE / WA_INACTIVE
                    finished = true;
                    return 0;
                case 0x0014: // WM_ERASEBKGND
                    var area = new Win32.Rect(0, 0, bounds.Width, bounds.Height);
                    return Win32.FillRect((nint)wp, in area, brush);
                case 0x0133 when lp == edit: // WM_CTLCOLOREDIT
                    Win32.SetTextColor((nint)wp, palette.TextColorRef);
                    SetBkColor((nint)wp, palette.InputColorRef);
                    return editBrush;
                case 0x0111: // WM_COMMAND
                    if (lp == edit && (wp >> 16) == 0x0300 && saveButton != 0)
                        EnableWindow(saveButton, ReadTitle().Length == 0 ? 0 : 1);
                    else if (lp != 0 && (wp & 0xFFFF) == saveId) Commit();
                    else if (lp != 0 && (wp & 0xFFFF) == cancelId) finished = true;
                    return 0;
                default:
                    return null;
            }
        }
    }

    private static bool HasImeComposition(nint edit)
    {
        nint context = ImmGetContext(edit);
        if (context == 0) return false;
        try { return ImmGetCompositionString(context, 8, 0, 0) > 0; }
        finally { ImmReleaseContext(edit, context); }
    }

    [LibraryImport("user32.dll")] private static partial nint SetFocus(nint window);
    [LibraryImport("user32.dll")] private static partial int EnableWindow(nint window, int enabled);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowEnabled(nint window);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
    private static unsafe partial int GetWindowText(nint window, char* text, int capacity);
    [LibraryImport("gdi32.dll")] private static partial uint SetBkColor(nint dc, uint color);
    [LibraryImport("uxtheme.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetWindowTheme(nint window, string? application, string? classList);
    [LibraryImport("imm32.dll")] private static partial nint ImmGetContext(nint window);
    [LibraryImport("imm32.dll")] private static partial int ImmReleaseContext(nint window, nint context);
    [LibraryImport("imm32.dll", EntryPoint = "ImmGetCompositionStringW")]
    private static partial int ImmGetCompositionString(nint context, uint index, nint buffer, uint bytes);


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

}
