using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

// Native declarations are shared by the UI host and its STA Shell dispatcher.
public static unsafe partial class Win32
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; public Point(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
        public Rect(int x, int y, int width, int height) { Left = x; Top = y; Right = x + width; Bottom = y + height; }
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct Message { public nint Hwnd; public uint Id; public nuint WParam; public nint LParam; public uint Time; public Point Point; public uint Private; }
    [StructLayout(LayoutKind.Sequential)]
    public struct WindowClass
    {
        public uint Size, Style;
        public delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint> Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public char* MenuName;
        public char* ClassName;
        public nint SmallIcon;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct Paint
    {
        public nint Dc; public int Erase; public Rect Rectangle; public int Restore, Update;
        public fixed byte Reserved[32];
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct NotifyIcon
    {
        public uint Size; public nint Window; public uint Id, Flags, Callback;
        public nint Icon; public fixed char Tip[128]; public uint State, StateMask;
        public fixed char Info[256]; public uint Version; public fixed char InfoTitle[64];
        public uint InfoFlags; public Guid Guid; public nint BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MonitorInfo
    {
        public uint Size; public Rect Bounds, Work; public uint Flags; public fixed char Device[32];
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct MinMaxInfo { public Point Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }
    [StructLayout(LayoutKind.Sequential)]
    public struct WindowPosition
    {
        public nint Window, After;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)] public static partial nint GetModuleHandle(string? name);
    [LibraryImport("kernel32.dll")] public static partial uint GetCurrentThreadId();
    [LibraryImport("user32.dll", EntryPoint = "RegisterClassExW", SetLastError = true)] public static partial ushort RegisterClassEx(ref WindowClass value);
    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)] public static partial nint CreateWindowEx(uint ex, string cls, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")] public static partial nint DefWindowProc(nint hwnd, uint msg, nuint wp, nint lp);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowTextW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SetWindowText(nint hwnd, string title);
    [LibraryImport("user32.dll", EntryPoint = "GetMessageW", SetLastError = true)] public static partial int GetMessage(out Message message, nint window, uint min, uint max);
    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")] public static partial int PeekMessage(out Message message, nint window, uint min, uint max, uint remove);
    [LibraryImport("user32.dll")] public static partial int TranslateMessage(in Message message);
    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")] public static partial nint DispatchMessage(in Message message);
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)] public static partial int PostMessage(nint hwnd, uint msg, nuint wp, nint lp);
    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW", SetLastError = true)] public static partial int PostThreadMessage(uint thread, uint msg, nuint wp, nint lp);
    [LibraryImport("user32.dll")] public static partial void PostQuitMessage(int code);
    [LibraryImport("user32.dll")] public static partial int DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll")] public static partial int DestroyIcon(nint icon);
    [LibraryImport("user32.dll")] public static partial int ShowWindow(nint hwnd, int command);
    [LibraryImport("user32.dll")] public static partial int SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [LibraryImport("user32.dll")] public static partial int UpdateWindow(nint hwnd);
    [LibraryImport("gdi32.dll", EntryPoint = "CreateCompatibleDC")] public static partial nint CreateCompatibleDc(nint dc);
    [LibraryImport("gdi32.dll", EntryPoint = "DeleteDC")] public static partial int DeleteDc(nint dc);
    [LibraryImport("gdi32.dll")] public static partial int GdiFlush();
    [LibraryImport("gdi32.dll")] public static partial int PtInRegion(nint region, int x, int y);
    [LibraryImport("user32.dll")] public static partial int GetWindowRect(nint hwnd, out Rect rect);
    [LibraryImport("user32.dll")] public static partial int GetClientRect(nint hwnd, out Rect rect);
    [LibraryImport("user32.dll")] public static partial int ClientToScreen(nint hwnd, ref Point point);
    [LibraryImport("user32.dll")] public static partial int ScreenToClient(nint hwnd, ref Point point);
    [LibraryImport("user32.dll")] public static partial nint GetWindow(nint hwnd, uint command);
    [LibraryImport("user32.dll")] public static partial nint GetAncestor(nint hwnd, uint flags);
    [LibraryImport("user32.dll")] public static partial int SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")] public static partial int IsWindow(nint hwnd);
    [LibraryImport("user32.dll")] public static partial int IsWindowVisible(nint hwnd);
    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)] public static partial nint FindWindowEx(nint parent, nint after, string? cls, string? name);
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")] public static partial nint SendMessage(nint hwnd, uint msg, nuint wp, nint lp);
    [LibraryImport("user32.dll")] public static partial int ReleaseCapture();
    [LibraryImport("user32.dll")] public static partial nint SetCapture(nint hwnd);
    [LibraryImport("user32.dll")] public static partial nint GetCapture();
    [LibraryImport("user32.dll")] public static partial short GetAsyncKeyState(int key);
    [LibraryImport("user32.dll")] public static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] public static partial int GetSystemMetricsForDpi(int index, uint dpi);
    [LibraryImport("user32.dll")] public static partial nint WindowFromPoint(Point point);
    [LibraryImport("user32.dll")] public static partial nint SetCursor(nint cursor);
    [LibraryImport("user32.dll")] public static partial uint GetDpiForWindow(nint hwnd);
    [LibraryImport("user32.dll")] public static partial nint SetThreadDpiAwarenessContext(nint context);
    [LibraryImport("user32.dll")] public static partial nint GetWindowDpiAwarenessContext(nint hwnd);
    [LibraryImport("user32.dll")] public static partial int LogicalToPhysicalPointForPerMonitorDPI(nint hwnd, ref Point point);
    [LibraryImport("user32.dll")] public static partial int PhysicalToLogicalPointForPerMonitorDPI(nint hwnd, ref Point point);
    [LibraryImport("user32.dll")] public static partial int EnumDisplayMonitors(nint dc, nint clip, delegate* unmanaged[Stdcall]<nint, nint, Rect*, nint, int> callback, nint data);
    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")] public static partial int GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", StringMarshalling = StringMarshalling.Utf16)] public static partial int EnumDisplayDevices(string device, uint index, DisplayDevice* value, uint flags);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct DisplayDevice { public uint Size; public fixed char Name[32]; public fixed char Description[128]; public uint State; public fixed char Id[128]; public fixed char Key[128]; }
    [LibraryImport("user32.dll")] public static partial int GetCursorPos(out Point point);
    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)] public static partial uint RegisterWindowMessage(string text);
    [LibraryImport("user32.dll")] public static partial nuint SetTimer(nint hwnd, nuint id, uint interval, nint callback);
    [LibraryImport("user32.dll")] public static partial int KillTimer(nint hwnd, nuint id);
    [LibraryImport("user32.dll")] public static partial nint CreatePopupMenu();
    [LibraryImport("user32.dll", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)] public static partial int AppendMenu(nint menu, uint flags, nuint id, string? text);
    [LibraryImport("user32.dll")] public static partial uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint parameters);
    [LibraryImport("user32.dll")] public static partial uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
    [LibraryImport("user32.dll")] public static partial int DestroyMenu(nint menu);
    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)] public static partial int MessageBox(nint hwnd, string text, string title, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "LoadIconW")] public static partial nint LoadIcon(nint instance, nint name);
    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW")] public static partial nint LoadCursor(nint instance, nint name);
    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")] public static partial int ShellNotifyIcon(uint command, ref NotifyIcon data);
    [LibraryImport("user32.dll")] public static partial nint BeginPaint(nint hwnd, out Paint paint);
    [LibraryImport("user32.dll")] public static partial int EndPaint(nint hwnd, in Paint paint);
    [LibraryImport("user32.dll")] public static partial int InvalidateRect(nint hwnd, nint rect, int erase);
    [LibraryImport("user32.dll")] public static partial int FillRect(nint dc, in Rect rect, nint brush);
    [LibraryImport("gdi32.dll")] public static partial nint CreateSolidBrush(uint color);
    [LibraryImport("gdi32.dll")] public static partial int DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] public static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] public static partial int SetBkMode(nint dc, int mode);
    [LibraryImport("gdi32.dll")] public static partial uint SetTextColor(nint dc, uint color);
    [LibraryImport("gdi32.dll", EntryPoint = "CreateFontW", StringMarshalling = StringMarshalling.Utf16)] public static partial nint CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeout, uint charset, uint outPrecision, uint clipPrecision, uint quality, uint pitch, string face);
    [LibraryImport("gdi32.dll")] public static partial nint CreateRectRgn(int left, int top, int right, int bottom);
    [LibraryImport("gdi32.dll")] public static partial nint CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);
    [LibraryImport("gdi32.dll")] public static partial nint CreatePolygonRgn(ReadOnlySpan<Point> points, int count, int mode);
    [LibraryImport("dwmapi.dll")] public static partial int DwmSetWindowAttribute(nint hwnd, uint attribute, in uint value, uint size);
    [LibraryImport("gdi32.dll")] public static partial int CombineRgn(nint target, nint one, nint two, int mode);
    [LibraryImport("user32.dll")] public static partial int SetWindowRgn(nint hwnd, nint region, int redraw);
    [LibraryImport("user32.dll")] public static partial int GetWindowRgn(nint hwnd, nint region);
    [LibraryImport("user32.dll")] public static partial nint BeginDeferWindowPos(int count);
    [LibraryImport("user32.dll")] public static partial nint DeferWindowPos(nint info, nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
    [LibraryImport("user32.dll")] public static partial int EndDeferWindowPos(nint info);
    [LibraryImport("comctl32.dll")] private static partial int InitCommonControlsEx(in CommonControls controls);

    public static bool InitializeListViewControls() => InitializeCommonControls(1);

    internal static bool InitializeToolTipControls() => InitializeCommonControls(4);

    private static bool InitializeCommonControls(uint classes)
    {
        var controls = new CommonControls((uint)sizeof(CommonControls), classes);
        return InitCommonControlsEx(in controls) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CommonControls(uint size, uint classes)
    {
        public readonly uint Size = size;
        public readonly uint Classes = classes;
    }

}
