using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public static unsafe partial class DesktopFileRename
{
    private const int MaximumLength = 255;

    public static string? Show(string name, Win32.Rect caption, bool selectWholeName, nint owner = 0)
    {
        var monitor = DesktopCoordinates.GetMonitorAtPoint(new(caption.Left + caption.Width / 2, caption.Top))
            ?? DesktopCoordinates.GetMonitorAtCursor();
        uint dpi = monitor?.Dpi ?? 96;
        var work = monitor?.WorkArea ?? new Win32.Rect(0, 0, Win32.GetSystemMetrics(0), Win32.GetSystemMetrics(1));
        var font = new DesktopIconFont(dpi);
        int borderPadding = Math.Max(2, (int)Math.Round(4 * dpi / 96d));
        int width = Math.Clamp(caption.Width, Math.Min(work.Width, font.PixelSize * 4), work.Width);
        int height = Math.Min(font.LineHeight + borderPadding, work.Height);
        int left = Math.Clamp(caption.Left + (caption.Width - width) / 2, work.Left, work.Right - width);
        int top = Math.Clamp(caption.Top - borderPadding / 2, work.Top, work.Bottom - height);
        var bounds = new Win32.Rect(left, top, width, height);
        bool ready = false, finished = false, confirmed = false;
        nint popup = 0;
        nint? EditHostProcedure(uint message, nuint wp, nint lp)
        {
            bool deactivated = message == 0x0006 && ready && (wp & 0xFFFF) == 0; // WM_ACTIVATE / WA_INACTIVE
            if (!deactivated && message != 0x0010) return null; // WM_CLOSE
            Finish(deactivated);
            return 0;
        }
        void Finish(bool commit)
        {
            if (finished) return;
            confirmed = commit;
            finished = true;
            if (popup != 0) Win32.PostMessage(popup, 0, 0, 0);
        }

        using var window = new NativeWindow("重命名", 0x80000000, 0x00000088, bounds, owner,
            EditHostProcedure, error => { System.Diagnostics.Debug.WriteLine(error); Finish(false); });
        popup = window.Handle;
        const uint editStyle = 0x50800081; // WS_CHILD | WS_VISIBLE | WS_BORDER | ES_CENTER | ES_AUTOHSCROLL
        nint edit = Win32.CreateWindowEx(0, "EDIT", name, editStyle, 0, 0, width, height,
            window.Handle, 0, Win32.GetModuleHandle(null), 0);
        if (edit == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        nint handle = Win32.CreateFont(-font.PixelSize, 0, 0, 0, font.Weight, 0, 0, 0, 1, 0, 0, 0, 0, font.Family);
        try
        {
            if (handle != 0) Win32.SendMessage(edit, 0x0030, (nuint)handle, 1); // WM_SETFONT
            Win32.SendMessage(edit, 0x00C5, MaximumLength, 0); // EM_SETLIMITTEXT
            Win32.SetWindowPos(window.Handle, -1, left, top, width, height, 0x0040); // SWP_SHOWWINDOW
            Win32.SetForegroundWindow(window.Handle);
            SetFocus(edit);
            int extension = Path.GetExtension(name).Length;
            Win32.SendMessage(edit, 0x00B1, 0, selectWholeName || extension == name.Length ? -1 : name.Length - extension);
            ready = true;

            while (!finished)
            {
                int result = Win32.GetMessage(out var message, 0, 0, 0);
                if (result < 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                if (result == 0)
                {
                    Win32.PostQuitMessage((int)message.WParam);
                    return null;
                }
                if (message.Hwnd == edit && message.Id == 0x0100 && message.WParam is 0x0D or 0x1B &&
                    !HasImeComposition(edit))
                {
                    confirmed = message.WParam == 0x0D;
                    break;
                }
                Win32.TranslateMessage(in message);
                Win32.DispatchMessage(in message);
            }
            if (!confirmed) return null;
            char* buffer = stackalloc char[MaximumLength + 1];
            int length = GetWindowText(edit, buffer, MaximumLength + 1);
            var value = new ReadOnlySpan<char>(buffer, length).Trim();
            return value.IsEmpty ? null : new string(value);
        }
        finally
        {
            ready = false;
            Win32.DestroyWindow(edit);
            if (handle != 0) Win32.DeleteObject(handle);
        }
    }

    private static bool HasImeComposition(nint edit)
    {
        nint context = ImmGetContext(edit);
        if (context == 0) return false;
        try { return ImmGetCompositionString(context, 8, 0, 0) > 0; } // GCS_COMPSTR
        finally { ImmReleaseContext(edit, context); }
    }

    [LibraryImport("user32.dll")] private static partial nint SetFocus(nint window);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
    private static partial int GetWindowText(nint window, char* text, int capacity);
    [LibraryImport("imm32.dll")] private static partial nint ImmGetContext(nint window);
    [LibraryImport("imm32.dll")] private static partial int ImmReleaseContext(nint window, nint context);
    [LibraryImport("imm32.dll", EntryPoint = "ImmGetCompositionStringW")]
    private static partial int ImmGetCompositionString(nint context, uint index, nint buffer, uint bytes);
}
