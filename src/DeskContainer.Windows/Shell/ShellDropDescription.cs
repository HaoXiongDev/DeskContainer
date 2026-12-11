using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

internal static unsafe partial class ShellDropDescription
{
    private const int BufferLength = 260;
    private const uint GlobalMemory = 1;
    private const int DefaultImage = -1, NoDropImage = 0;
    private static readonly ushort DescriptionFormat = (ushort)RegisterClipboardFormat("DropDescription");
    private static readonly ushort ShowTextFormat = (ushort)RegisterClipboardFormat("IsShowingText");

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

    internal static void EnableDragText(nint data) =>
        Set(data, NewFormat(ShowTextFormat), sizeof(int), 1);

    private static void Set(nint data, Format format, nuint bytes, int value)
    {
        const uint movableZeroInitialized = 0x42;
        nint memory = GlobalAlloc(movableZeroInitialized, bytes);
        if (memory == 0) return;
        try
        {
            var address = (int*)GlobalLock(memory);
            if (address == null) return;
            *address = value;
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
}
