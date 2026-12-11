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
    private const uint DropEffects = 7;
    private static readonly Guid UnknownId = new("00000000-0000-0000-C000-000000000046");
    private readonly nint _window;
    private readonly Func<nint, uint, uint?> _localEffect;
    private readonly Func<nint, Win32.Point, bool> _localDrop;
    private readonly Func<Win32.Point, string?>? _itemAt;
    private readonly Action<Win32.Point, string[]>? _externalDrop;
    private readonly Action<Exception> _reportFailure;
    private readonly ShellDragImage _dragImage;
    private IFileDropTarget? _target;
    private nint _currentData;
    private string? _targetName;
    private bool _targetInitialized;
    private bool _rejected;
    private bool _disposed;
    private uint _allowed, _hoverEffect;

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
        _dragImage = new(reportFailure);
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
            if (_currentData != 0) DragLeave();
            _currentData = data; // OLE retains the object until DragLeave/Drop.
            _allowed = effect;
            int result = UpdateTarget(keys, point, ref effect);
            _hoverEffect = effect;
            _dragImage.Enter(_window, data, point, effect);
            return result;
        }
        catch (Exception ex) { return Fail(ex, ref effect); }
    }

    public int DragOver(uint keys, Win32.Point point, ref uint effect)
    {
        try
        {
            int result = UpdateTarget(keys, point, ref effect);
            _hoverEffect = effect;
            _dragImage.Over(point, effect);
            return result;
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
            uint? local = _localEffect(data, _allowed);
            string? name = _itemAt?.Invoke(point);
            effect = 0;
            // Only deliver to the target that received DragEnter and the current hover feedback.
            if (!_targetInitialized || (_hoverEffect & DropEffects) == 0 || !SameData(data, _currentData) || local == 0 ||
                !string.Equals(name, _targetName, StringComparison.OrdinalIgnoreCase))
            {
                _target?.DragLeave();
                return 0;
            }
            if (_target is not null)
            {
                string[] names = name is null && _externalDrop is not null ? FileDropTarget.ReadPaths(data) : [];
                effect = _allowed;
                int result = _target.Drop(data, keys, point, ref effect);
                if (result < 0) effect = 0;
                _dragImage.Drop(data, point, effect);
                if (result >= 0 && effect != 0 && names.Length > 0) _externalDrop?.Invoke(point, names);
                return result;
            }
            if (name is null && local is > 0 && _localDrop(data, point)) effect = local.Value;
            _dragImage.Drop(data, point, effect);
            return 0;
        }
        catch (Exception ex) { return Fail(ex, ref effect); }
        finally { Reset(); }
    }

    private unsafe int UpdateTarget(uint keys, Win32.Point point, ref uint effect)
    {
        if (_currentData == 0) { effect = 0; return 0; }
        effect = _allowed;
        uint? local = _localEffect(_currentData, effect);
        if (local == 0)
        {
            if (_targetInitialized) LeaveTarget();
            Reject(ref effect);
            return 0;
        }
        string? name = _itemAt?.Invoke(point);
        if (_targetInitialized && string.Equals(name, _targetName, StringComparison.OrdinalIgnoreCase))
        {
            if (_target is not null) return CompleteFeedback(_target.DragOver(keys, point, ref effect), ref effect);
            effect = name is null ? local ?? 0 : 0;
            return CompleteFeedback(0, ref effect);
        }

        LeaveTarget();
        ShellDropDescription.Reset(_currentData);
        _rejected = false;
        _targetInitialized = true;
        _targetName = name;
        nint pointer;
        try
        {
            if (name is null && local.HasValue) { effect = local.Value; return 0; }
            pointer = name is null ? DesktopShellSession.GetDesktopFolderDropTarget(_window) :
                DesktopShellSession.GetItemDropTarget(name, _window);
        }
        catch (DesktopShellException error) when (name is not null)
        {
            if (error.HResult is not (unchecked((int)0x80004001) or NativeMethods.E_NOINTERFACE))
                _reportFailure(error);
            Reject(ref effect);
            return 0;
        }
        try { _target = UniqueComInterfaceMarshaller<IFileDropTarget>.ConvertToManaged((void*)pointer); }
        finally { ComVtbl.Release(pointer); }
        return CompleteFeedback(_target!.DragEnter(_currentData, keys, point, ref effect), ref effect);
    }

    private int CompleteFeedback(int result, ref uint effect)
    {
        if (result < 0 || (effect & DropEffects) == 0) Reject(ref effect);
        else _rejected = false;
        return result;
    }

    private void Reject(ref uint effect)
    {
        effect = 0;
        if (!_rejected) ShellDropDescription.Reset(_currentData, rejected: true);
        _rejected = true;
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
        _hoverEffect = 0;
        if (_currentData != 0) Reject(ref effect);
        else effect = 0;
        _dragImage.Leave();
        _reportFailure(ex);
        return NativeMethods.E_FAIL;
    }

    private void LeaveTarget()
    {
        _targetInitialized = false;
        var previous = _target;
        _target = null;
        try { previous?.DragLeave(); }
        finally { ComRelease.FinalRelease(previous); }
    }

    private void Reset()
    {
        _dragImage.Leave();
        if (_currentData != 0) ShellDropDescription.Reset(_currentData);
        _currentData = 0;
        _targetName = null;
        _targetInitialized = false;
        _rejected = false;
        _allowed = _hoverEffect = 0;
        ComRelease.FinalRelease(_target);
        _target = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RevokeDragDrop(_window);
        DragLeave();
        _dragImage.Dispose();
    }

    [LibraryImport("ole32.dll")] private static partial int RegisterDragDrop(nint hwnd, nint target);
    [LibraryImport("ole32.dll")] private static partial int RevokeDragDrop(nint hwnd);
}
