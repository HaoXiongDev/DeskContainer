using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

internal static unsafe partial class ShellDropDescription
{
    private const int BufferLength = 260;
    private const uint GlobalMemory = 1;
    private const int DefaultImage = -1, NoDropImage = 0;
    private static readonly ushort DescriptionFormat = (ushort)RegisterClipboardFormat("DropDescription");
    private static readonly ushort ShowTextFormat = (ushort)RegisterClipboardFormat("IsShowingText");
    private static readonly ushort DragWindowFormat = (ushort)RegisterClipboardFormat("DragWindow");
    private static readonly ushort IsShowingLayeredFormat = (ushort)RegisterClipboardFormat("IsShowingLayered");

    [StructLayout(LayoutKind.Sequential)]
    private struct Format
    {
        public ushort Id;
        public nint Target;
        public uint Aspect;
        public int Index;
        public uint Media;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Medium
    {
        public uint Type;
        public nint Handle, Release;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Description
    {
        public int Image;
        public fixed char Message[BufferLength], Insert[BufferLength];
    }

    public static void Reset(nint data, bool rejected = false)
    {
        var format = NewFormat(DescriptionFormat);
        var queryData = (delegate* unmanaged[Stdcall]<nint, Format*, int>)(*(nint**)data)[5];
        if (queryData(data, &format) != 0) return;
        Set(data, format, (nuint)sizeof(Description), rejected ? NoDropImage : DefaultImage);
    }

    internal static void OpenWith(nint data, string application, uint effect) =>
        Set(data, NewFormat(DescriptionFormat), (nuint)sizeof(Description), (int)effect, application);

    internal static void EnableDragText(nint data) =>
        Set(data, NewFormat(ShowTextFormat), sizeof(int), 1);

    internal static bool IsShowingLayered(nint data)
    {
        if (data == 0 || IsShowingLayeredFormat == 0) return false;
        var format = NewFormat(IsShowingLayeredFormat);
        Medium medium = default;
        var getData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int>)(*(nint**)data)[3];
        if (getData(data, &format, &medium) != 0) return false;
        try
        {
            if (medium.Type != GlobalMemory || medium.Handle == 0 || GlobalSize(medium.Handle) < sizeof(int)) return false;
            nint address = GlobalLock(medium.Handle);
            if (address == 0) return false;
            try { return *(int*)address != 0; }
            finally { GlobalUnlock(medium.Handle); }
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    internal static void RefreshDragWindow(nint data)
    {
        var format = NewFormat(DragWindowFormat);
        Medium medium = default;
        var getData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int>)(*(nint**)data)[3];
        if (getData(data, &format, &medium) != 0) return;
        try
        {
            // DragWindow stores a DWORD HWND, including in 64-bit processes.
            if (medium.Type != GlobalMemory || GlobalSize(medium.Handle) < sizeof(uint)) return;
            nint address = GlobalLock(medium.Handle);
            if (address == 0) return;
            uint window = *(uint*)address;
            GlobalUnlock(medium.Handle);
            if (window != 0) Win32.PostMessage(unchecked((nint)(nuint)window), 0x0403, 0, 0); // DDWM_UPDATEWINDOW
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    private static void Set(nint data, Format format, nuint bytes, int value, string? application = null)
    {
        const uint movableZeroInitialized = 0x42;
        nint memory = GlobalAlloc(movableZeroInitialized, bytes);
        if (memory == 0) return;
        try
        {
            var address = (int*)GlobalLock(memory);
            if (address == null) return;
            *address = value;
            if (application is not null)
            {
                var description = (Description*)address;
                "使用 %1 打开".AsSpan().CopyTo(new Span<char>(description->Message, BufferLength));
                application.AsSpan(0, Math.Min(application.Length, BufferLength - 1))
                    .CopyTo(new Span<char>(description->Insert, BufferLength));
            }
            GlobalUnlock(memory);

            var medium = new Medium { Type = GlobalMemory, Handle = memory };
            var setData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int, int>)(*(nint**)data)[7];
            if (setData(data, &format, &medium, 1) >= 0) memory = 0; // IDataObject owns the medium.
        }
        finally { if (memory != 0) GlobalFree(memory); }
    }

    private static Format NewFormat(ushort id) => new() { Id = id, Aspect = 1, Index = -1, Media = GlobalMemory };

    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormat(string format);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalAlloc(uint flags, nuint bytes);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalFree(nint memory);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint memory);
    [LibraryImport("kernel32.dll")] private static partial int GlobalUnlock(nint memory);
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint memory);
    [LibraryImport("ole32.dll")] private static partial void ReleaseStgMedium(ref Medium medium);
}
