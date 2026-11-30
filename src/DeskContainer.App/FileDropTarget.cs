using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using DeskContainer.Windows;

namespace DeskContainer.App;

[GeneratedComInterface]
[Guid("00000122-0000-0000-C000-000000000046")]
internal partial interface IFileDropTarget
{
    [PreserveSig] int DragEnter(nint data, uint keys, Win32.Point point, ref uint effect);
    [PreserveSig] int DragOver(uint keys, Win32.Point point, ref uint effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int Drop(nint data, uint keys, Win32.Point point, ref uint effect);
}

[GeneratedComClass]
internal sealed partial class FileDropTarget : IFileDropTarget, IDisposable
{
    private readonly nint _window;
    private readonly Func<bool> _canDrop;
    private readonly Action<string[]> _drop;
    private readonly Action<bool> _highlight;
    private readonly SynchronizationContext _context;
    private bool _supported;

    [StructLayout(LayoutKind.Sequential)]
    private struct Format { public ushort Id; public nint Target; public uint Aspect; public int Index; public uint Medium; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Medium { public uint Type; public nint Handle; public nint Release; }
    [LibraryImport("ole32.dll")] private static partial int RegisterDragDrop(nint hwnd, nint target);
    [LibraryImport("ole32.dll")] private static partial int RevokeDragDrop(nint hwnd);
    [LibraryImport("ole32.dll")] private static partial void ReleaseStgMedium(ref Medium medium);
    [LibraryImport("shell32.dll", EntryPoint = "DragQueryFileW")]
    private static unsafe partial uint DragQueryFile(nint drop, uint index, char* file, uint length);

    public unsafe FileDropTarget(nint window, Func<bool> canDrop, Action<string[]> drop, Action<bool> highlight)
    {
        _window = window;
        _canDrop = canDrop;
        _drop = drop;
        _highlight = highlight;
        _context = SynchronizationContext.Current ?? throw new InvalidOperationException("文件拖放目标必须在窗口线程创建。");
        void* pointer = ComInterfaceMarshaller<IFileDropTarget>.ConvertToUnmanaged(this);
        try
        {
            int hr = RegisterDragDrop(window, (nint)pointer);
            if (hr < 0) throw new DesktopShellException("RegisterDragDrop", hr);
        }
        finally { ComInterfaceMarshaller<IFileDropTarget>.Free(pointer); }
    }

    public unsafe int DragEnter(nint data, uint keys, Win32.Point point, ref uint effect)
    {
        try
        {
            var format = new Format { Id = 15, Aspect = 1, Index = -1, Medium = 1 };
            var query = (delegate* unmanaged[Stdcall]<nint, Format*, int>)(*(nint**)data)[5];
            _supported = query(data, &format) >= 0;
            return DragOver(keys, point, ref effect);
        }
        catch (Exception exception) { return Fail(exception, ref effect); }
    }

    public int DragOver(uint keys, Win32.Point point, ref uint effect)
    {
        try
        {
            effect = _supported && _canDrop() ? AllowedEffect(effect) : 0;
            _highlight(effect != 0);
            return 0;
        }
        catch (Exception exception) { return Fail(exception, ref effect); }
    }

    private static uint AllowedEffect(uint allowed) => (allowed & 4) != 0 ? 4u : allowed & 1;

    public int DragLeave()
    {
        _supported = false;
        try { _highlight(false); return 0; }
        catch (Exception exception) { uint effect = 0; return Fail(exception, ref effect); }
    }

    public unsafe int Drop(nint data, uint keys, Win32.Point point, ref uint effect)
    {
        try
        {
            effect = _supported && _canDrop() ? AllowedEffect(effect) : 0;
            _highlight(false);
            if (effect == 0) return 0;
            var format = new Format { Id = 15, Aspect = 1, Index = -1, Medium = 1 };
            Medium medium = default;
            var getData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int>)(*(nint**)data)[3];
            int hr = getData(data, &format, &medium);
            if (hr < 0) { effect = 0; return hr; }
            string[] paths;
            try
            {
                uint count = DragQueryFile(medium.Handle, uint.MaxValue, null, 0);
                paths = new string[checked((int)count)];
                for (uint index = 0; index < count; index++)
                {
                    uint length = DragQueryFile(medium.Handle, index, null, 0);
                    var buffer = new char[checked((int)length + 1)];
                    fixed (char* text = buffer)
                    {
                        uint copied = DragQueryFile(medium.Handle, index, text, (uint)buffer.Length);
                        paths[index] = new string(text, 0, checked((int)copied));
                    }
                }
            }
            finally { ReleaseStgMedium(ref medium); }
            // Process membership after returning from the source application's OLE drag loop.
            _context.Post(_ => _drop(paths), null);
            return 0;
        }
        catch (Exception exception) { return Fail(exception, ref effect); }
        finally { _supported = false; }
    }

    private static int Fail(Exception exception, ref uint effect)
    {
        effect = 0;
        AppLog.Write("ERROR", "读取拖放文件失败。", exception);
        return unchecked((int)0x80004005);
    }

    public void Dispose() => RevokeDragDrop(_window);
}
