using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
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

    public void PasteToDesktop(nint owner)
    {
        int hr = OleGetClipboard(out nint data);
        Check(hr, "OleGetClipboard");
        if (data == 0) return;
        nint pointer = 0;
        IFileDropTarget? target = null;
        try
        {
            uint preferred = ReadPreferredEffect(data);
            uint allowed = (preferred & 1) != 0 ? 1u : (preferred & 2) != 0 ? 2u : preferred == 4 ? 4u : 1u;
            uint keys = allowed switch { 1 => 8, 2 => 4, _ => 12 };
            pointer = DesktopShellSession.GetDesktopFolderDropTarget(owner);
            target = UniqueComInterfaceMarshaller<IFileDropTarget>.ConvertToManaged((void*)pointer)!;
            uint effect = allowed;
            Check(target.DragEnter(data, keys, default, ref effect), "IDropTarget::DragEnter");
            if (effect == 0)
            {
                target.DragLeave();
                return;
            }

            effect = allowed;
            Check(target.Drop(data, keys, default, ref effect), "IDropTarget::Drop");
        }
        finally
        {
            ComRelease.FinalRelease(target);
            ComVtbl.Release(pointer);
            ComVtbl.Release(data);
        }
    }

    private static Format NewFormat() => new() { Id = PreferredEffect, Aspect = 1, Index = -1, Media = 1 };

    private static uint ReadPreferredEffect(nint data)
    {
        var format = NewFormat();
        Medium medium = default;
        var getData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int>)(*(nint**)data)[3];
        if (getData(data, &format, &medium) < 0) return 0;
        try
        {
            if (medium.Type != 1 || GlobalSize(medium.Handle) < sizeof(uint)) return 0;
            nint address = GlobalLock(medium.Handle);
            if (address == 0) return 0;
            try { return *(uint*)address & 7; }
            finally { GlobalUnlock(medium.Handle); }
        }
        finally { ReleaseStgMedium(ref medium); }
    }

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
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint memory);
    [LibraryImport("ole32.dll")] private static partial int OleSetClipboard(nint data);
    [LibraryImport("ole32.dll")] private static partial int OleGetClipboard(out nint data);
    [LibraryImport("ole32.dll")] private static partial int OleIsCurrentClipboard(nint data);
    [LibraryImport("ole32.dll")] private static partial int OleFlushClipboard();
    [LibraryImport("ole32.dll")] private static partial void ReleaseStgMedium(ref Medium medium);
    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormat(string format);
}
