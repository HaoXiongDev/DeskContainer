using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

// Native declarations are shared by the UI host and its STA Shell dispatcher.
public static unsafe partial class Win32
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; public Point(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPixelsPerMeter, YPixelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct LayerBlend
    {
        public byte Operation, Flags, ConstantAlpha, AlphaFormat;
    }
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
    [LibraryImport("user32.dll")] public static partial int DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint frame, nint brush, uint flags);
    [LibraryImport("user32.dll")] public static partial int SetLayeredWindowAttributes(nint window, uint color, byte alpha, uint flags);
    [LibraryImport("user32.dll")] public static partial int ShowWindow(nint hwnd, int command);
    [LibraryImport("user32.dll")] public static partial int SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [LibraryImport("user32.dll")] public static partial int UpdateWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int UpdateLayeredWindow(nint window, nint destinationDc,
        Point* destination, Point* size, nint sourceDc, Point* source, uint key, LayerBlend* blend, uint flags);
    [LibraryImport("gdi32.dll", EntryPoint = "CreateCompatibleDC")] public static partial nint CreateCompatibleDc(nint dc);
    [LibraryImport("gdi32.dll", EntryPoint = "DeleteDC")] public static partial int DeleteDc(nint dc);
    [LibraryImport("gdi32.dll", EntryPoint = "CreateDIBSection")] private static partial nint CreateDibSection(nint dc,
        in BitmapInfoHeader header, uint usage, out nint bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] public static partial int GdiFlush();
    [LibraryImport("gdi32.dll")] public static partial int PtInRegion(nint region, int x, int y);
    [LibraryImport("user32.dll")] public static partial int GetWindowRect(nint hwnd, out Rect rect);
    [LibraryImport("user32.dll")] public static partial int GetClientRect(nint hwnd, out Rect rect);
    [LibraryImport("user32.dll")] public static partial int ClientToScreen(nint hwnd, ref Point point);
    [LibraryImport("user32.dll")] public static partial int ScreenToClient(nint hwnd, ref Point point);
    [LibraryImport("user32.dll")] public static partial nint GetWindow(nint hwnd, uint command);
    [LibraryImport("user32.dll")] public static partial nint GetAncestor(nint hwnd, uint flags);
    [LibraryImport("user32.dll")] public static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] public static partial int SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")] public static partial int IsWindow(nint hwnd);
    [LibraryImport("user32.dll")] public static partial int IsWindowVisible(nint hwnd);
    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)] public static partial nint FindWindowEx(nint parent, nint after, string? cls, string? name);
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")] public static partial nint SendMessage(nint hwnd, uint msg, nuint wp, nint lp);
    [LibraryImport("user32.dll")] public static partial int ReleaseCapture();
    [LibraryImport("user32.dll")] public static partial nint SetCapture(nint hwnd);
    [LibraryImport("user32.dll")] public static partial nint GetCapture();
    [LibraryImport("user32.dll")] public static partial short GetAsyncKeyState(int key);
    [LibraryImport("user32.dll")] public static partial nint WindowFromPoint(Point point);
    [LibraryImport("user32.dll")] public static partial nint SetCursor(nint cursor);
    [LibraryImport("user32.dll")] public static partial uint GetDpiForWindow(nint hwnd);
    [LibraryImport("user32.dll")] public static partial nint SetThreadDpiAwarenessContext(nint context);
    [LibraryImport("user32.dll")] public static partial nint GetWindowDpiAwarenessContext(nint hwnd);
    [LibraryImport("user32.dll")] public static partial int LogicalToPhysicalPointForPerMonitorDPI(nint hwnd, ref Point point);
    [LibraryImport("user32.dll")] public static partial int PhysicalToLogicalPointForPerMonitorDPI(nint hwnd, ref Point point);
    [LibraryImport("user32.dll")] public static partial nint MonitorFromPoint(Point point, uint flags);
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
    [LibraryImport("user32.dll")] public static partial uint TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
    [LibraryImport("user32.dll")] public static partial int DestroyMenu(nint menu);
    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)] public static partial int MessageBox(nint hwnd, string text, string title, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "LoadIconW")] public static partial nint LoadIcon(nint instance, nint name);
    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW")] public static partial nint LoadCursor(nint instance, nint name);
    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")] public static partial int ShellNotifyIcon(uint command, ref NotifyIcon data);
    [LibraryImport("user32.dll")] public static partial nint BeginPaint(nint hwnd, out Paint paint);
    [LibraryImport("user32.dll")] public static partial int EndPaint(nint hwnd, in Paint paint);
    [LibraryImport("uxtheme.dll")] public static partial int BufferedPaintInit();
    [LibraryImport("uxtheme.dll")] public static partial int BufferedPaintUnInit();
    [LibraryImport("uxtheme.dll")] public static partial int EndBufferedPaint(nint buffer, int updateTarget);
    [LibraryImport("uxtheme.dll")] private static partial nint BeginBufferedPaint(nint target, in Rect bounds,
        int format, nint parameters, out nint bufferDc);

    public static nint BeginBufferedPaint(nint target, in Rect bounds, out nint bufferDc) =>
        BeginBufferedPaint(target, in bounds, 0, 0, out bufferDc); // BPBF_COMPATIBLEBITMAP

    [LibraryImport("user32.dll")] public static partial int InvalidateRect(nint hwnd, nint rect, int erase);
    [LibraryImport("user32.dll")] public static partial int FillRect(nint dc, in Rect rect, nint brush);
    [LibraryImport("user32.dll", EntryPoint = "DrawTextW", StringMarshalling = StringMarshalling.Utf16)] public static partial int DrawText(nint dc, string text, int length, ref Rect rect, uint flags);
    [LibraryImport("gdi32.dll")] public static partial nint CreateSolidBrush(uint color);
    [LibraryImport("gdi32.dll")] public static partial int DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] public static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] public static partial int SetBkMode(nint dc, int mode);
    [LibraryImport("gdi32.dll")] public static partial uint SetTextColor(nint dc, uint color);
    [LibraryImport("gdi32.dll", EntryPoint = "CreateFontW", StringMarshalling = StringMarshalling.Utf16)] public static partial nint CreateFont(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeout, uint charset, uint outPrecision, uint clipPrecision, uint quality, uint pitch, string face);
    [LibraryImport("gdi32.dll")] public static partial nint CreateRectRgn(int left, int top, int right, int bottom);
    [LibraryImport("gdi32.dll")] public static partial nint CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);
    [LibraryImport("gdi32.dll", EntryPoint = "SaveDC")] public static partial int SaveDc(nint dc);
    [LibraryImport("gdi32.dll", EntryPoint = "RestoreDC")] public static partial int RestoreDc(nint dc, int state);
    [LibraryImport("gdi32.dll")] public static partial int ExtSelectClipRgn(nint dc, nint region, int mode);
    [LibraryImport("gdi32.dll", EntryPoint = "LPtoDP")] private static partial int LogicalToDevice(nint dc, Point* points, int count);
    [LibraryImport("dwmapi.dll")] public static partial int DwmSetWindowAttribute(nint hwnd, uint attribute, in uint value, uint size);
    [LibraryImport("gdi32.dll")] public static partial int CombineRgn(nint target, nint one, nint two, int mode);
    [LibraryImport("user32.dll")] public static partial int SetWindowRgn(nint hwnd, nint region, int redraw);
    [LibraryImport("user32.dll")] public static partial int GetWindowRgn(nint hwnd, nint region);
    [LibraryImport("comctl32.dll")] private static partial int InitCommonControlsEx(in CommonControls controls);
    [LibraryImport("gdi32.dll")] private static partial int FillRgn(nint dc, nint region, nint brush);
    [LibraryImport("msimg32.dll")] private static partial int GradientFill(nint dc, GradientVertex* vertices,
        uint vertexCount, GradientRectangle* mesh, uint meshCount, uint mode);

    public static bool InitializeListViewControls()
    {
        const uint listViewClasses = 1;
        var controls = new CommonControls((uint)sizeof(CommonControls), listViewClasses);
        return InitCommonControlsEx(in controls) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CommonControls(uint size, uint classes)
    {
        public readonly uint Size = size;
        public readonly uint Classes = classes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct GradientVertex(int x, int y, uint color)
    {
        public readonly int X = x, Y = y;
        public readonly ushort Red = (ushort)((color & 0xFF) << 8);
        public readonly ushort Green = (ushort)(color & 0xFF00);
        public readonly ushort Blue = (ushort)((color >> 8) & 0xFF00);
        public readonly ushort Alpha = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct GradientRectangle(uint upperLeft, uint lowerRight)
    {
        public readonly uint UpperLeft = upperLeft, LowerRight = lowerRight;
    }

    public static void FillGradientRect(nint dc, Rect bounds, uint from, uint to, bool vertical)
    {
        GradientVertex* vertices = stackalloc GradientVertex[2]
        {
            new(bounds.Left, bounds.Top, from),
            new(bounds.Right, bounds.Bottom, to),
        };
        var mesh = new GradientRectangle(0, 1);
        GradientFill(dc, vertices, 2, &mesh, 1, vertical ? 1u : 0u);
    }

    public static bool SetRoundedWindowRegion(nint window, int width, int height, int radius)
    {
        if (radius == 0) return SetWindowRgn(window, 0, 1) != 0;
        nint region = CreateRoundRectRgn(0, 0, width, height, 2 * radius, 2 * radius);
        if (region == 0) return false;
        // User32 owns the region after SetWindowRgn succeeds.
        if (SetWindowRgn(window, region, 1) != 0) return true;
        DeleteObject(region);
        return false;
    }

    public static nint CreateRoundedClipRegion(nint dc, Rect bounds, int radius)
    {
        Point* corners = stackalloc Point[2] { new(bounds.Left, bounds.Top), new(bounds.Right, bounds.Bottom) };
        // ExtSelectClipRgn expects device coordinates, including the paint buffer's origin.
        if (LogicalToDevice(dc, corners, 2) == 0) return 0;
        return radius > 0
            ? CreateRoundRectRgn(corners[0].X, corners[0].Y, corners[1].X, corners[1].Y, 2 * radius, 2 * radius)
            : CreateRectRgn(corners[0].X, corners[0].Y, corners[1].X, corners[1].Y);
    }

    public static nint CreateArgbBitmap(nint dc, int width, int height, out nint bits)
    {
        var header = new BitmapInfoHeader
        {
            Size = (uint)sizeof(BitmapInfoHeader), Width = width, Height = -height, Planes = 1, BitCount = 32,
        };
        return CreateDibSection(dc, in header, 0, out bits, 0, 0);
    }

    public static bool PresentArgbWindow(nint window, nint dc, int width, int height) =>
        PresentArgbWindow(window, dc, width, height, position: null);

    public static bool PresentArgbWindow(nint window, nint dc, int width, int height, Point? position)
    {
        var size = new Point(width, height);
        var destination = position.GetValueOrDefault();
        Point origin = default;
        var blend = new LayerBlend { ConstantAlpha = 255, AlphaFormat = 1 };
        return UpdateLayeredWindow(window, 0, position.HasValue ? &destination : null, &size, dc, &origin, 0, &blend, 2) != 0;
    }

    public static void FillRoundedRect(nint dc, Rect bounds, int radius, nint brush, int? bottomClip)
    {
        nint region = CreateRoundRectRgn(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, 2 * radius, 2 * radius);
        if (region == 0) return;
        try
        {
            if (bottomClip is { } bottom)
            {
                nint clip = CreateRectRgn(bounds.Left, bounds.Top, bounds.Right, bottom);
                if (clip == 0) return;
                try
                {
                    const int intersect = 1; // RGN_AND
                    if (CombineRgn(region, region, clip, intersect) == 0) return;
                }
                finally { DeleteObject(clip); }
            }
            FillRgn(dc, region, brush);
        }
        finally { DeleteObject(region); }
    }
}
