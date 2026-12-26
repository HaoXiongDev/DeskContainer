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
internal sealed partial class DesktopDropSource(Func<bool> cancelled, uint button = 1, nint data = 0) : IDesktopDropSource
{
    public int QueryContinueDrag(int escape, uint keys) =>
        escape != 0 || cancelled() || (keys & (3u ^ button)) != 0 ? 0x40101 : (keys & button) == 0 ? 0x40100 : 0;

    public int GiveFeedback(uint effect)
    {
        if (ShouldUseCleanArrowCursor(effect, data != 0 && ShellDropDescription.IsShowingLayered(data)))
        {
            Win32.SetCursor(Win32.LoadCursor(0, 32512)); // IDC_ARROW
            return 0; // S_OK
        }
        return 0x40102; // DRAGDROP_S_USEDEFAULTCURSORS
    }

    internal static bool ShouldUseCleanArrowCursor(uint effect, bool showingLayered) =>
        effect != 0 && showingLayered;

    public static unsafe uint Drag(nint data, Func<bool> cancelled, bool rightButton = false, uint allowed = 7)
    {
        void* pointer = ComInterfaceMarshaller<IDesktopDropSource>.ConvertToUnmanaged(
            new DesktopDropSource(cancelled, rightButton ? 2u : 1u, data));
        try
        {
            int hr = DoDragDrop(data, (nint)pointer, allowed, out uint effect);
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
    private const uint MouseButtons = 1 | 2 | 16; // MK_LBUTTON | MK_RBUTTON | MK_MBUTTON
    private static readonly Guid UnknownId = new("00000000-0000-0000-C000-000000000046");
    private readonly nint _window;
    private readonly Func<nint, uint, uint?> _localEffect;
    private readonly Func<nint, Win32.Point, bool> _localDrop;
    private readonly Func<Win32.Point, string?>? _itemAt;
    private readonly Action<Win32.Point, string[]>? _externalDrop;
    private readonly Func<string?, IFileDropTarget> _resolveTarget;
    private readonly Action<Exception> _reportFailure;
    private readonly ShellDragImage _dragImage;
    private readonly int _itemResolveDelayMs;
    private IFileDropTarget? _target;
    private nint _currentData;
    private string? _targetName;
    private string? _pendingItemName;
    private long _pendingItemTick;
    private bool _targetInitialized;
    private bool _useLocalLayout;
    private uint _dragButton;
    private bool _rejected;
    private bool _disposed;
    private uint _allowed, _lastEffect;
    public Func<Win32.Point, string[], Action<bool>>? BeginFileTransfer { get; init; }

    public unsafe DesktopDropTarget(nint window, Func<nint, uint, uint?> localEffect,
        Func<nint, Win32.Point, bool> localDrop, Action<Exception> reportFailure)
        : this(window, localEffect, localDrop, reportFailure, null, null) { }

    public unsafe DesktopDropTarget(nint window, Func<nint, uint, uint?> localEffect,
        Func<nint, Win32.Point, bool> localDrop, Action<Exception> reportFailure,
        Func<Win32.Point, string?>? itemAt, Action<Win32.Point, string[]>? externalDrop)
        : this(window, localEffect, localDrop, reportFailure, itemAt, externalDrop, 0) { }

    public unsafe DesktopDropTarget(nint window, Func<nint, uint, uint?> localEffect,
        Func<nint, Win32.Point, bool> localDrop, Action<Exception> reportFailure,
        Func<Win32.Point, string?>? itemAt, Action<Win32.Point, string[]>? externalDrop, int itemResolveDelayMs)
        : this(window, localEffect, localDrop, reportFailure, itemAt, externalDrop, name => ResolveShellTarget(window, name), itemResolveDelayMs) { }

    internal unsafe DesktopDropTarget(nint window, Func<nint, uint, uint?> localEffect,
        Func<nint, Win32.Point, bool> localDrop, Action<Exception> reportFailure,
        Func<Win32.Point, string?>? itemAt, Action<Win32.Point, string[]>? externalDrop, Func<string?, IFileDropTarget> resolveTarget,
        int itemResolveDelayMs = 0)
    {
        _window = window;
        _localEffect = localEffect;
        _localDrop = localDrop;
        _reportFailure = reportFailure;
        _itemAt = itemAt;
        _externalDrop = externalDrop;
        _resolveTarget = resolveTarget;
        _itemResolveDelayMs = Math.Max(0, itemResolveDelayMs);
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
            _dragButton = keys & MouseButtons;
            int result = UpdateTarget(keys, point, ref effect);
            _lastEffect = effect;
            _dragImage.Enter(_window, data, point, effect);
            return result;
        }
        catch (Exception ex) { return Fail(ex, ref effect); }
    }

    public int DragOver(uint keys, Win32.Point point, ref uint effect)
    {
        try
        {
            if (_dragButton == 0) _dragButton = keys & MouseButtons;
            string? previous = _targetName;
            bool rejected = _rejected, local = _useLocalLayout;
            int result = UpdateTarget(keys, point, ref effect);
            if (previous != _targetName || rejected != _rejected || local != _useLocalLayout || effect != _lastEffect)
                _dragImage.Update(_window, _currentData, point, effect);
            else
                _dragImage.Over(point, effect);
            _lastEffect = effect;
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
        bool detached = false;
        try
        {
            effect = 0;
            if (!SameData(data, _currentData))
            {
                _target?.DragLeave();
                return 0;
            }
            // Our child targets do not receive OLE's drag loop. Preserve the initiating button after
            // release so the Shell can distinguish direct opening from the right-drag action menu.
            uint shellKeys = (keys & ~MouseButtons) | _dragButton;
            // OLE may move to a different desktop item between the last DragOver and Drop.
            int feedback = UpdateTarget(shellKeys, point, ref effect, immediate: true);
            if (feedback < 0 || (effect & DropEffects) == 0)
            {
                _target?.DragLeave();
                return feedback;
            }
            if (_target is not null)
            {
                string[] names = _targetName is null && (_externalDrop is not null || BeginFileTransfer is not null)
                    ? FileDropTarget.ReadPaths(data) : [];
                if (BeginFileTransfer is { } begin && _dragButton == 1 && effect is 1 or 2 && names.Length != 0 &&
                    _localEffect(data, _allowed) is null && ShellTransfer.TryMarshal(data, out nint reference))
                {
                    try
                    {
                        uint allowed = effect;
                        _target.DragLeave();
                        _dragImage.Drop(data, point, effect);
                        Reset();
                        detached = true;
                        // The desktop can receive Shell notifications or another drag while waiting.
                        effect = 0;
                        var finish = begin(point, names);
                        try
                        {
                            var outcome = ShellTransfer.Wait(ShellTransfer.Run(() =>
                                ShellTransfer.Drop(reference, shellKeys, point, allowed)));
                            effect = outcome.Result < 0 ? 0 : ChooseEffect(outcome.Effect & allowed, keys);
                            return outcome.Result;
                        }
                        finally { finish(effect != 0); }
                    }
                    finally { ComVtbl.Release(reference); }
                }
                effect = _allowed;
                int result = _target.Drop(data, shellKeys, point, ref effect);
                effect = result < 0 ? 0 : ChooseEffect(effect & _allowed, keys);
                _dragImage.Drop(data, point, effect);
                if (result >= 0 && effect != 0 && _targetName is null && !_useLocalLayout)
                    _externalDrop?.Invoke(point, names);
                return result;
            }
            if (!_localDrop(data, point)) effect = 0;
            _dragImage.Drop(data, point, effect);
            return 0;
        }
        catch (Exception ex) when (detached)
        {
            effect = 0;
            _reportFailure(ex);
            return NativeMethods.E_FAIL;
        }
        catch (Exception ex) { return Fail(ex, ref effect); }
        finally { if (!detached) Reset(); }
    }

    private int UpdateTarget(uint keys, Win32.Point point, ref uint effect, bool immediate = false)
    {
        if (_currentData == 0) { effect = 0; return 0; }
        effect = _allowed;
        uint? local = _localEffect(_currentData, effect);
        if (local == 0)
        {
            if (_targetInitialized) LeaveTarget();
            _pendingItemName = null;
            Reject(ref effect);
            return 0;
        }
        string? name = _itemAt?.Invoke(point);
        if (name is not null && !immediate && _itemResolveDelayMs > 0 && local.HasValue && (_dragButton & 2) == 0 && (keys & (8u | 32u)) == 0)
        {
            if (!string.Equals(_targetName, name, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(_pendingItemName, name, StringComparison.OrdinalIgnoreCase))
                {
                    _pendingItemName = name;
                    _pendingItemTick = Environment.TickCount64;
                }
                if (Environment.TickCount64 - _pendingItemTick < _itemResolveDelayMs) name = null;
            }
        }
        else if (name is null) _pendingItemName = null;
        bool useLocalLayout = name is null && local.HasValue && (_dragButton & 2) == 0 && (keys & (8u | 32u)) == 0;
        if (_targetInitialized && useLocalLayout == _useLocalLayout && string.Equals(name, _targetName, StringComparison.OrdinalIgnoreCase))
        {
            if (_target is not null) return CompleteFeedback(_target.DragOver(keys, point, ref effect), keys, ref effect);
            effect = name is null ? local ?? 0 : 0;
            return CompleteFeedback(0, keys, ref effect);
        }

        // The helper belongs to the window. Only the child Shell target changes between icons.
        LeaveTarget();
        ShellDropDescription.Reset(_currentData);
        _rejected = false;
        _targetInitialized = true;
        _targetName = name;
        _useLocalLayout = useLocalLayout;
        try
        {
            if (useLocalLayout) { effect = local!.Value; return 0; }
            _target = _resolveTarget(name);
        }
        catch (DesktopShellException error) when (name is not null)
        {
            if (error.HResult is not (unchecked((int)0x80004001) or NativeMethods.E_NOINTERFACE))
                _reportFailure(error);
            Reject(ref effect);
            return 0;
        }
        return CompleteFeedback(_target.DragEnter(_currentData, keys, point, ref effect), keys, ref effect);
    }

    internal static unsafe IFileDropTarget ResolveShellTarget(nint window, string? name)
    {
        // The desktop surface lives behind normal windows. Let Explorer own its transfer
        // UI independently, retaining native async extraction and source move semantics.
        nint pointer = name is null ? DesktopShellSession.GetDesktopFolderDropTarget(0) :
            DesktopShellSession.GetItemDropTarget(name, window);
        try { return UniqueComInterfaceMarshaller<IFileDropTarget>.ConvertToManaged((void*)pointer)!; }
        finally { ComVtbl.Release(pointer); }
    }

    private int CompleteFeedback(int result, uint keys, ref uint effect)
    {
        effect = ChooseEffect(effect & _allowed, keys);
        if (result < 0 || effect == 0) Reject(ref effect);
        else _rejected = false;
        return result;
    }

    internal static uint ChooseEffect(uint effects, uint keys)
    {
        const uint copy = 1, move = 2, link = 4;
        const uint shift = 4, control = 8, alt = 32;
        uint modifiers = keys & (shift | control | alt);
        uint preferred = modifiers switch
        {
            shift => move,
            control => copy,
            shift | control or alt => link,
            _ => 0,
        };
        if ((effects & preferred) != 0) return preferred;
        if ((effects & move) != 0) return move;
        if ((effects & copy) != 0) return copy;
        return effects & link;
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
        _pendingItemName = null;
        _targetInitialized = false;
        _rejected = false;
        _allowed = 0;
        _dragButton = 0;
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
