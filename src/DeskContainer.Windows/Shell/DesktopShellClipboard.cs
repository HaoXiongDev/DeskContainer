using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public sealed unsafe partial class DesktopShellClipboard : IDisposable
{
    private static readonly ushort PreferredEffect = (ushort)RegisterClipboardFormat("Preferred DropEffect");
    private nint _owned;
    public bool IsCurrent => _owned != 0 && OleIsCurrentClipboard(_owned) == 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct Format
    {
        public ushort Id;
        public nint TargetDevice;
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

    internal void Set(nint data, bool cut)
    {
        const uint movable = 2;
        nint memory = GlobalAlloc(movable, sizeof(uint));
        if (memory == 0) throw new OutOfMemoryException();
        try
        {
            nint value = GlobalLock(memory);
            if (value == 0) throw new InvalidOperationException("无法写入 Shell 剪贴板格式。");
            *(uint*)value = cut ? 2u : 1u;
            GlobalUnlock(memory);

            var format = NewFormat();
            var medium = new Medium { Type = 1, Handle = memory };
            var setData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int, int>)(*(nint**)data)[7];
            Check(setData(data, &format, &medium, 1), "IDataObject::SetData");
            memory = 0; // IDataObject owns HGLOBAL after a successful SetData.
            Check(OleSetClipboard(data), "OleSetClipboard");
            ComVtbl.QueryInterface(data, new Guid("0000010E-0000-0000-C000-000000000046"), out nint owned);
            ComVtbl.Release(_owned);
            _owned = owned;
        }
        finally { if (memory != 0) GlobalFree(memory); }
    }

    private static Format NewFormat() => new() { Id = PreferredEffect, Aspect = 1, Index = -1, Media = 1 };

    private static void Check(int hr, string operation)
    {
        if (hr < 0) throw new DesktopShellException(operation, hr);
    }

    public void Dispose()
    {
        if (_owned == 0) return;
        if (OleIsCurrentClipboard(_owned) == 0) OleFlushClipboard();
        ComVtbl.Release(_owned);
        _owned = 0;
    }

    [LibraryImport("kernel32.dll")] private static partial nint GlobalAlloc(uint flags, nuint bytes);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalFree(nint memory);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint memory);
    [LibraryImport("kernel32.dll")] private static partial int GlobalUnlock(nint memory);
    [LibraryImport("ole32.dll")] private static partial int OleSetClipboard(nint data);
    [LibraryImport("ole32.dll")] private static partial int OleIsCurrentClipboard(nint data);
    [LibraryImport("ole32.dll")] private static partial int OleFlushClipboard();
    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormat(string format);
}
