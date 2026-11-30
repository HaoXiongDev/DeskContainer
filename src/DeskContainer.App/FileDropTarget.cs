using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal static class DropEffectPolicy
{
    public const uint None = 0;
    public const uint Copy = 1;
    public const uint Move = 2;
    public const uint Link = 4;

    public static uint HoverEffect(uint allowed, bool moveMode) =>
        moveMode
            ? ((allowed & Move) != 0 ? Move : (allowed & Copy) != 0 ? Copy : allowed & Link)
            : ((allowed & Link) != 0 ? Link : allowed & Copy);

    // In move mode, DeskContainer performs the file move itself after Drop returns.
    // Returning DROPEFFECT_NONE (paired with CFSTR_PERFORMEDDROPEFFECT = DROPEFFECT_NONE)
    // guarantees the drag source (Explorer) will never also move or delete the source file.
    public static uint DropResultEffect(uint allowed, bool moveMode) =>
        moveMode ? None : HoverEffect(allowed, moveMode: false);
}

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
    private readonly Func<bool> _isMoveMode;
    private readonly Action<string[]> _drop;
    private readonly Action<bool> _highlight;
    private readonly SynchronizationContext _context;
    private readonly ushort _shellIdListFormat;
    private readonly ushort _performedDropEffectFormat;
    private bool _hasDrop;
    private bool _hasShellIdList;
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
    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormat(string format);

    public unsafe FileDropTarget(
        nint window,
        Func<bool> canDrop,
        Func<bool> isMoveMode,
        Action<string[]> drop,
        Action<bool> highlight)
    {
        _window = window;
        _canDrop = canDrop;
        _isMoveMode = isMoveMode;
        _drop = drop;
        _highlight = highlight;
        _context = SynchronizationContext.Current ?? throw new InvalidOperationException("文件拖放目标必须在窗口线程创建。");
        _shellIdListFormat = (ushort)RegisterClipboardFormat("Shell IDList Array");
        _performedDropEffectFormat = (ushort)RegisterClipboardFormat("Performed DropEffect");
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
            var query = (delegate* unmanaged[Stdcall]<nint, Format*, int>)(*(nint**)data)[5];
            var dropFormat = CreateFormat(15);
            _hasDrop = query(data, &dropFormat) >= 0;
            _hasShellIdList = false;
            if (_shellIdListFormat != 0)
            {
                var idListFormat = CreateFormat(_shellIdListFormat);
                _hasShellIdList = query(data, &idListFormat) >= 0;
            }
            _supported = _hasDrop || _hasShellIdList;
            return DragOver(keys, point, ref effect);
        }
        catch (Exception exception) { return Fail(exception, ref effect); }
    }

    public int DragOver(uint keys, Win32.Point point, ref uint effect)
    {
        try
        {
            effect = _supported && _canDrop() ? DropEffectPolicy.HoverEffect(effect, _isMoveMode()) : 0;
            _highlight(effect != 0);
            return 0;
        }
        catch (Exception exception) { return Fail(exception, ref effect); }
    }

    public int DragLeave()
    {
        _supported = false;
        _hasDrop = false;
        _hasShellIdList = false;
        try { _highlight(false); return 0; }
        catch (Exception exception) { uint effect = 0; return Fail(exception, ref effect); }
    }

    public unsafe int Drop(nint data, uint keys, Win32.Point point, ref uint effect)
    {
        try
        {
            bool moveMode = _isMoveMode();
            uint hoverEffect = _supported && _canDrop() ? DropEffectPolicy.HoverEffect(effect, moveMode) : 0;
            _highlight(false);
            if (hoverEffect == 0) { effect = 0; return 0; }

            string[] paths = [];
            if (_hasShellIdList && _shellIdListFormat != 0)
                paths = TryReadShellIdList(data);

            if (paths.Length == 0 && _hasDrop)
            {
                if (!TryReadDropFiles(data, out paths, out int hr))
                {
                    effect = 0;
                    return hr;
                }
            }

            if (moveMode)
                SetPerformedDropEffectNone(data);

            effect = DropEffectPolicy.DropResultEffect(effect, moveMode);
            if (paths.Length > 0)
            {
                // Process membership or physical move after returning from the source application's OLE drag loop.
                _context.Post(_ => _drop(paths), null);
            }
            return 0;
        }
        catch (Exception exception) { return Fail(exception, ref effect); }
        finally
        {
            _supported = false;
            _hasDrop = false;
            _hasShellIdList = false;
        }
    }

    private static Format CreateFormat(ushort formatId) =>
        new() { Id = formatId, Aspect = 1, Index = -1, Medium = 1 };

    private unsafe string[] TryReadShellIdList(nint data)
    {
        var format = CreateFormat(_shellIdListFormat);
        Medium medium = default;
        var getData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int>)(*(nint**)data)[3];
        if (getData(data, &format, &medium) < 0 || medium.Handle == 0) return [];
        try { return DesktopStorage.ReadShellIdListParsingNames(medium.Handle); }
        finally { ReleaseStgMedium(ref medium); }
    }

    private static unsafe bool TryReadDropFiles(nint data, out string[] paths, out int hr)
    {
        paths = [];
        var format = CreateFormat(15);
        Medium medium = default;
        var getData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int>)(*(nint**)data)[3];
        hr = getData(data, &format, &medium);
        if (hr < 0) return false;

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
            return true;
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    private unsafe void SetPerformedDropEffectNone(nint data)
    {
        if (_performedDropEffectFormat == 0) return;
        nint handle = DesktopStorage.CreatePerformedDropEffectHandle(DropEffectPolicy.None);
        if (handle == 0) return;

        var format = CreateFormat(_performedDropEffectFormat);
        var medium = new Medium { Type = 1, Handle = handle };
        var setData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int, int>)(*(nint**)data)[7];
        int hr = setData(data, &format, &medium, 1);
        if (hr < 0) DesktopStorage.FreeGlobal(handle);
    }

    private static int Fail(Exception exception, ref uint effect)
    {
        effect = 0;
        AppLog.Write("ERROR", "读取拖放文件失败。", exception);
        return unchecked((int)0x80004005);
    }

    public void Dispose() => RevokeDragDrop(_window);
}
