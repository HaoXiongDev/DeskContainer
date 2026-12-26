using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public static unsafe partial class Win32
{
    [LibraryImport("user32.dll")] public static partial int ShowWindow(nint hwnd, int command);
    [LibraryImport("user32.dll")] public static partial nint GetAncestor(nint hwnd, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")] internal static partial int GetWindowLong(nint window, int index);
    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static partial int GetClassName(nint window, char* name, int count);

    public static bool HasClass(nint window, ReadOnlySpan<char> name)
    {
        char* buffer = stackalloc char[256];
        int count = GetClassName(window, buffer, 256);
        return count != 0 && new ReadOnlySpan<char>(buffer, count).SequenceEqual(name);
    }
}
