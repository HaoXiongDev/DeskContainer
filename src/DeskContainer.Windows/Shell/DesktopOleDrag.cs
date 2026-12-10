using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

[GeneratedComInterface]
[Guid("00000121-0000-0000-C000-000000000046")]
internal partial interface IDesktopDropSource
{
    [PreserveSig] int QueryContinueDrag(int escape, uint keys);
    [PreserveSig] int GiveFeedback(uint effect);
}

[GeneratedComClass]
internal sealed partial class DesktopDropSource(Func<bool> cancelled) : IDesktopDropSource
{
    public int QueryContinueDrag(int escape, uint keys) =>
        escape != 0 || cancelled() ? 0x40101 : (keys & 1) == 0 ? 0x40100 : 0;

    public int GiveFeedback(uint effect) => 0x40102; // DRAGDROP_S_USEDEFAULTCURSORS

    public static unsafe uint Drag(nint data, Func<bool> cancelled)
    {
        void* pointer = ComInterfaceMarshaller<IDesktopDropSource>.ConvertToUnmanaged(new DesktopDropSource(cancelled));
        try
        {
            int hr = DoDragDrop(data, (nint)pointer, 7, out uint effect);
            if (hr < 0) throw new DesktopShellException("DoDragDrop", hr);
            return hr == 0x40100 ? effect : 0;
        }
        finally { ComInterfaceMarshaller<IDesktopDropSource>.Free(pointer); }
    }

    [LibraryImport("ole32.dll")] private static partial int DoDragDrop(nint data, nint source, uint allowed, out uint effect);
}

[GeneratedComClass]
public sealed partial class DesktopDropTarget : IFileDropTarget, IDisposable
{
    private static readonly Guid UnknownId = new("00000000-0000-0000-C000-000000000046");
    private readonly nint _window;
    private readonly Func<nint, uint, uint?> _localEffect;
    private readonly Func<nint, Win32.Point, bool> _localDrop;
    private readonly Func<Win32.Point, string?>? _itemAt;
    private readonly Action<Win32.Point, string[]>? _externalDrop;
    private readonly Action<Exception> _reportFailure;
    private IFileDropTarget? _target;
    private nint _currentData;
    private string? _targetName;
    private bool _targetInitialized;
    private bool _targetIsBackground;
    private uint _allowed;

    public unsafe DesktopDropTarget(nint window, Func<nint, uint, uint?> localEffect,
        Func<nint, Win32.Point, bool> localDrop, Action<Exception> reportFailure)
        : this(window, localEffect, localDrop, reportFailure, null, null) { }

    public unsafe DesktopDropTarget(nint window, Func<nint, uint, uint?> localEffect,
        Func<nint, Win32.Point, bool> localDrop, Action<Exception> reportFailure,
        Func<Win32.Point, string?>? itemAt, Action<Win32.Point, string[]>? externalDrop)
    {
        _window = window;
        _localEffect = localEffect;
        _localDrop = localDrop;
        _reportFailure = reportFailure;
        _itemAt = itemAt;
        _externalDrop = externalDrop;
        void* pointer = ComInterfaceMarshaller<IFileDropTarget>.ConvertToUnmanaged(this);
        try
        {
            int hr = RegisterDragDrop(window, (nint)pointer);
            if (hr < 0) throw new DesktopShellException("RegisterDragDrop", hr);
        }
        finally { ComInterfaceMarshaller<IFileDropTarget>.Free(pointer); }
    }

    public int DragEnter(nint data, uint keys, Win32.Point point, ref uint effect)
    {
        try
        {
            _currentData = data; // OLE retains the object until DragLeave/Drop.
            _allowed = effect;
            return UpdateTarget(keys, point, ref effect);
        }
        catch (Exception ex) { return Fail(ex, ref effect); }
    }

    public int DragOver(uint keys, Win32.Point point, ref uint effect)
    {
        try
        {
            return UpdateTarget(keys, point, ref effect);
        }
        catch (Exception ex) { return Fail(ex, ref effect); }
    }

    public int DragLeave()
    {
        try { return _target?.DragLeave() ?? 0; }
        catch (Exception ex) { uint effect = 0; return Fail(ex, ref effect); }
        finally { Reset(); }
    }

    public int Drop(nint data, uint keys, Win32.Point point, ref uint effect)
    {
        try
        {
            int updated = UpdateTarget(keys, point, ref effect);
            if (updated < 0 || effect == 0)
            {
                _target?.DragLeave();
                return updated;
            }
            if (_target is not null)
            {
                string[] names = _targetIsBackground && _externalDrop is not null ? FileDropTarget.ReadPaths(data) : [];
                effect = _allowed;
                int result = _target.Drop(data, keys, point, ref effect);
                if (result >= 0 && effect != 0 && names.Length > 0) _externalDrop?.Invoke(point, names);
                return result;
            }
            uint local = _localEffect(data, effect) ?? 0;
            effect = local != 0 && _localDrop(data, point) ? local : 0;
            return 0;
        }
        catch (Exception ex) { return Fail(ex, ref effect); }
        finally { Reset(); }
    }

    private unsafe int UpdateTarget(uint keys, Win32.Point point, ref uint effect)
    {
        effect = _allowed;
        uint? local = _localEffect(_currentData, effect);
        if (local == 0) { effect = 0; return 0; }
        string? name = _itemAt?.Invoke(point);
        if (_targetInitialized && string.Equals(name, _targetName, StringComparison.OrdinalIgnoreCase))
        {
            if (_target is not null) return _target.DragOver(keys, point, ref effect);
            effect = local ?? 0;
            return 0;
        }

        _target?.DragLeave();
        ComRelease.FinalRelease(_target);
        _target = null;
        _targetInitialized = true;
        _targetName = name;
        _targetIsBackground = name is null;
        nint pointer;
        try
        {
            if (name is null && local.HasValue) { effect = local.Value; return 0; }
            pointer = name is null ? DesktopShellSession.GetDesktopFolderDropTarget(_window) :
                DesktopShellSession.GetItemDropTarget(name, _window);
        }
        catch (DesktopShellException) when (name is not null)
        {
            if (local.HasValue) { effect = local.Value; return 0; }
            _targetIsBackground = true;
            pointer = DesktopShellSession.GetDesktopFolderDropTarget(_window);
        }
        try { _target = UniqueComInterfaceMarshaller<IFileDropTarget>.ConvertToManaged((void*)pointer); }
        finally { ComVtbl.Release(pointer); }
        return _target!.DragEnter(_currentData, keys, point, ref effect);
    }

    public static bool SameData(nint left, nint right)
    {
        if (left == 0 || right == 0) return false;
        if (left == right) return true;
        if (ComVtbl.QueryInterface(left, UnknownId, out nint a) < 0) return false;
        try
        {
            if (ComVtbl.QueryInterface(right, UnknownId, out nint b) < 0) return false;
            try { return a == b; }
            finally { ComVtbl.Release(b); }
        }
        finally { ComVtbl.Release(a); }
    }

    private int Fail(Exception ex, ref uint effect)
    {
        effect = 0;
        _reportFailure(ex);
        return NativeMethods.E_FAIL;
    }

    private void Reset()
    {
        _currentData = 0;
        _targetName = null;
        _targetInitialized = false;
        _targetIsBackground = false;
        _allowed = 0;
        ComRelease.FinalRelease(_target);
        _target = null;
    }

    public void Dispose()
    {
        RevokeDragDrop(_window);
        Reset();
    }

    [LibraryImport("ole32.dll")] private static partial int RegisterDragDrop(nint hwnd, nint target);
    [LibraryImport("ole32.dll")] private static partial int RevokeDragDrop(nint hwnd);
}
