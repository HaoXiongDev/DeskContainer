using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace DeskContainer.Windows;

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
public sealed partial class FileDropTarget : IFileDropTarget, IDisposable
{
    private readonly nint _window;
    private readonly Func<bool> _canDrop;
    private readonly Action<string[]> _drop;
    private readonly Action<Win32.Point?> _highlight;
    private readonly Func<uint, uint> _chooseEffect;
    private readonly Action<Exception> _reportFailure;
    private readonly ShellDragImage _dragImage;
    private readonly SynchronizationContext _context;
    private readonly ushort _shellIdListFormat;
    private readonly Func<nint, uint, uint?>? _localEffect;
    private readonly Func<nint, Win32.Point, bool>? _localDrop;
    private readonly Func<string[], bool>? _acceptPaths;
    private readonly Action<Win32.Point?>? _previewAt;
    private string[]? _paths;
    private nint _currentData;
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
        Action<string[]> drop,
        Action<bool> highlight,
        Func<uint, uint> chooseEffect,
        Action<Exception> reportFailure,
        Func<nint, uint, uint?>? localEffect = null,
        Func<nint, Win32.Point, bool>? localDrop = null)
        : this(window, canDrop, drop, highlight, chooseEffect, reportFailure, localEffect, localDrop, null, null) { }

    public FileDropTarget(nint window, Func<bool> canDrop, Action<string[]> drop, Action<bool> highlight,
        Func<uint, uint> chooseEffect, Action<Exception> reportFailure, Func<nint, uint, uint?>? localEffect,
        Func<nint, Win32.Point, bool>? localDrop, Func<string[], bool>? acceptPaths, Action<Win32.Point?>? previewAt)
        : this(window, canDrop, drop, point => highlight(point.HasValue), chooseEffect, reportFailure,
            localEffect, localDrop, acceptPaths, previewAt) { }

    public unsafe FileDropTarget(nint window, Func<bool> canDrop, Action<string[]> drop, Action<Win32.Point?> highlight,
        Func<uint, uint> chooseEffect, Action<Exception> reportFailure, Func<nint, uint, uint?>? localEffect,
        Func<nint, Win32.Point, bool>? localDrop, Func<string[], bool>? acceptPaths, Action<Win32.Point?>? previewAt)
    {
        _window = window;
        _canDrop = canDrop;
        _drop = drop;
        _highlight = highlight;
        _chooseEffect = chooseEffect;
        _reportFailure = reportFailure;
        _dragImage = new(reportFailure);
        _localEffect = localEffect;
        _localDrop = localDrop;
        _acceptPaths = acceptPaths;
        _previewAt = previewAt;
        _context = SynchronizationContext.Current ?? throw new InvalidOperationException("文件拖放目标必须在窗口线程创建。");
        _shellIdListFormat = (ushort)RegisterClipboardFormat("Shell IDList Array");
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
            if (_currentData != 0) DragLeave();
            _allowed = effect;
            _currentData = data;
            _paths = null;
            ShellDropDescription.Reset(data);
            if (_localEffect?.Invoke(data, effect) is not null) return EnterWithPreview(data, keys, point, ref effect);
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
            if (_supported && _acceptPaths is not null)
            {
                _paths = ReadPaths(data, _hasShellIdList ? _shellIdListFormat : (ushort)0, _hasDrop);
                _supported = _paths.Length != 0 && _acceptPaths(_paths);
            }
            return EnterWithPreview(data, keys, point, ref effect);
        }
        catch (Exception exception) { return Fail(exception, ref effect); }
    }

    private int EnterWithPreview(nint data, uint keys, Win32.Point point, ref uint effect)
    {
        int result = DragOver(keys, point, ref effect);
        if (result >= 0) _dragImage.Enter(_window, data, point, effect);
        return result;
    }

    public int DragOver(uint keys, Win32.Point point, ref uint effect)
    {
        try
        {
            // A child application can return copy while the group requires move for sorting.
            // Negotiate each hover from the source's original offer, not the previous child's result.
            uint allowed = _applicationAt is null ? effect : _allowed;
            uint? local = _localEffect?.Invoke(_currentData, allowed);
            // Internal drags own the host's busy state. Their local effect is the edit gate.
            bool external = local is null && _canDrop();
            if (_applicationAt is not null)
            {
                if (local is > 0 || (external && (_hasDrop || _hasShellIdList)))
                {
                    if (UpdateApplication(keys, point, ref effect))
                    {
                        _dragImage.Over(point, effect);
                        return 0;
                    }
                }
                else ClearApplication();
            }
            effect = local ?? (_supported && external ? _chooseEffect(allowed) : 0);
            _highlight(effect != 0 ? point : null);
            _previewAt?.Invoke(local is > 0 ? point : null);
            _dragImage.Over(point, effect);
            return 0;
        }
        catch (Exception exception) { return Fail(exception, ref effect); }
    }

    public int DragLeave()
    {
        try { ClearApplication(); }
        catch (Exception error) { _reportFailure(error); }
        _currentData = 0;
        _supported = false;
        _hasDrop = false;
        _hasShellIdList = false;
        _paths = null;
        _dragImage.Leave();
        try { _highlight(null); _previewAt?.Invoke(null); return 0; }
        catch (Exception exception) { uint effect = 0; return Fail(exception, ref effect); }
    }

    public unsafe int Drop(nint data, uint keys, Win32.Point point, ref uint effect)
    {
        try
        {
            if (_confirmed) return DropApplication(data, keys, point, ref effect);
            if (_applicationAt is not null) effect = _allowed;
            _previewAt?.Invoke(null);
            if (_localEffect?.Invoke(data, effect) is uint local)
            {
                _highlight(null);
                effect = local != 0 && _localDrop?.Invoke(data, point) == true ? local : 0;
                return 0;
            }

            uint hoverEffect = _supported && _canDrop() ? _chooseEffect(effect) : 0;
            _highlight(null);
            if (hoverEffect == 0) { effect = 0; return 0; }

            string[] paths = _paths ?? ReadPaths(data, _hasShellIdList ? _shellIdListFormat : (ushort)0, _hasDrop);

            effect = paths.Length > 0 ? hoverEffect : 0;
            if (paths.Length > 0)
            {
                // Commit membership after returning from the source application's OLE drag loop.
                _context.Post(_ => _drop(paths), null);
            }
            return 0;
        }
        catch (Exception exception) { return Fail(exception, ref effect); }
        finally
        {
            _dragImage.Drop(data, point, effect);
            ClearApplication();
            _currentData = 0;
            _supported = false;
            _hasDrop = false;
            _hasShellIdList = false;
            _paths = null;
        }
    }

    private static Format CreateFormat(ushort formatId) =>
        new() { Id = formatId, Aspect = 1, Index = -1, Medium = 1 };

    internal static string[] ReadPaths(nint data) =>
        ReadPaths(data, (ushort)RegisterClipboardFormat("Shell IDList Array"), allowFiles: true);

    private static string[] ReadPaths(nint data, ushort shellIdListFormat, bool allowFiles)
    {
        string[] paths = shellIdListFormat == 0 ? [] : TryReadShellIdList(data, shellIdListFormat);
        return paths.Length == 0 && allowFiles && TryReadDropFiles(data, out var files, out _) ? files : paths;
    }

    private static unsafe string[] TryReadShellIdList(nint data, ushort shellIdListFormat)
    {
        var format = CreateFormat(shellIdListFormat);
        Medium medium = default;
        var getData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int>)(*(nint**)data)[3];
        if (getData(data, &format, &medium) < 0) return [];
        try { return medium.Type == 1 && medium.Handle != 0 ? DesktopStorage.ReadShellIdListParsingNames(medium.Handle) : []; }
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
            if (medium.Type != 1 || medium.Handle == 0) return false;
            paths = ReadDropHandle(medium.Handle);
            return true;
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    internal static unsafe string[] ReadDropHandle(nint handle)
    {
        if (handle == 0) return [];
        uint count = DragQueryFile(handle, uint.MaxValue, null, 0);
        var paths = new string[checked((int)count)];
        for (uint index = 0; index < count; index++)
        {
            uint length = DragQueryFile(handle, index, null, 0);
            var buffer = new char[checked((int)length + 1)];
            fixed (char* text = buffer)
            {
                uint copied = DragQueryFile(handle, index, text, (uint)buffer.Length);
                paths[index] = new string(text, 0, checked((int)copied));
            }
        }
        return paths;
    }

    private int Fail(Exception exception, ref uint effect)
    {
        effect = 0;
        try { ClearApplication(); _highlight(null); _previewAt?.Invoke(null); }
        catch (Exception cleanupError) { _reportFailure(cleanupError); }
        _reportFailure(exception);
        return unchecked((int)0x80004005);
    }

    public void Dispose()
    {
        ClearApplication();
        RevokeDragDrop(_window);
        _dragImage.Dispose();
    }
}
