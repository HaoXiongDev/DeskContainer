using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public static unsafe partial class Win32
{
    [LibraryImport("user32.dll")] public static partial nint GetShellWindow();
    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")] internal static partial int GetWindowLong(nint window, int index);
    [LibraryImport("user32.dll")] public static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] public static partial nint SetFocus(nint window);
    [LibraryImport("user32.dll")] public static partial short GetKeyState(int key);
    [LibraryImport("user32.dll")] public static partial int EndMenu();
    [LibraryImport("user32.dll")] public static partial int DrawFocusRect(nint dc, in Rect bounds);
    [LibraryImport("user32.dll", EntryPoint = "InsertMenuW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int InsertMenu(nint menu, uint position, uint flags, nuint item, string? label);
    [LibraryImport("user32.dll")] public static partial int AddClipboardFormatListener(nint window);
    [LibraryImport("user32.dll")] public static partial int RemoveClipboardFormatListener(nint window);
    [LibraryImport("user32.dll")] public static partial int GetPointerType(uint pointer, out uint type);
    [LibraryImport("user32.dll")] private static partial int TrackMouseEvent(ref MouseTracking tracking);

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseTracking
    {
        public uint Size, Flags;
        public nint Window;
        public uint HoverTime;
    }

    public static bool TrackMouseLeave(nint window)
    {
        var tracking = new MouseTracking { Size = (uint)sizeof(MouseTracking), Flags = 2, Window = window };
        return TrackMouseEvent(ref tracking) != 0;
    }
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static partial int GetClassName(nint window, char* name, int count);

    public static bool HasClass(nint window, ReadOnlySpan<char> name)
    {
        char* buffer = stackalloc char[256];
        int count = GetClassName(window, buffer, 256);
        return count != 0 && new ReadOnlySpan<char>(buffer, count).SequenceEqual(name);
    }
}
