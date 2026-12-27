using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App.Components;

internal sealed partial class IslandWindow
{
    private const uint DragStarted = 0x8042, DragEnded = 0x8043, DragTimer = 3, FeedbackTimer = 4;
    private const int VisibleRows = 2;
    private readonly ShelfStore _shelf = new();
    private readonly DesktopShellClipboard _clipboard = new();
    private FileDropTarget? _target, _edgeTarget;
    private NativeWindow? _edgeStrip;
    private ShellDragWatch? _dragWatch;
    private int _dragButton;
    private bool Incoming => _dragButton != 0;
    private bool _over, _outgoing, _dropExpanded;
    private Win32.Rect DropBounds => new((_width - Px(340)) / 2, FloatingTop, Px(340), Px(84));

    // Base proximity on the final drop bounds, independent of the animated shape.
    private Win32.Rect ApproachZone
    {
        get
        {
            var r = DropBounds;
            int margin = _dropExpanded ? Px(20) : 0;
            return new(r.Left - margin, 0, r.Width + 2 * margin, r.Bottom + margin);
        }
    }

    private void UpdateIncoming()
    {
        if (!Incoming || Win32.GetCursorPos(out var point) == 0) return;
        bool expand = Contains(ApproachZone, point.X - _x, point.Y - _y);
        if (expand == _dropExpanded) return;
        _dropExpanded = expand;
        Transition(keepDropRegion: !expand);
    }
    private string? _feedback;
    private uint? _pathCopySequence;
    private int _fileRevision, _panelBottom;
    private int _offset, _wheel, _hoverRow = -1, _downX, _downY, _version;
    private ShelfItem? _downItem;
    private readonly Dictionary<string, string> _fileKinds = new(StringComparer.OrdinalIgnoreCase);
    private int RowCount => Math.Min(VisibleRows, _shelf.Items.Count);
    private int Footer => 88 + Math.Max(1, RowCount) * 52;
    private int PanelBottom => Footer + 64;
    private Win32.Rect Row(int index) => Box(14, 62 + index * 52, 356, 46);
    private Win32.Rect RowLabelBounds(int index, int offset = 0) => Box(268, 74 + index * 52 + offset, 60, 22);
    private Win32.Rect CopyPathBounds(int index) => RowLabelBounds(index, _shelf.Items[_offset + index].Current ? 11 : 0);
    private Win32.Rect RemoveBounds(int index) => Box(334, 71 + index * 52, 28, 28);
    private Win32.Rect ClearBounds => Box(292, 20, 46, 28);
    private Win32.Rect CollapseBounds => Box(342, 20, 28, 28);

    private void InitializeShelf()
    {
        _dragWatch = new(_window.Handle, DragStarted);
        _target = CreateTarget(_window.Handle);
        _edgeStrip = SurfaceInputWindow.CreateDropStrip(_window.Handle, AppLog.WindowProcedureFailed);
        _edgeTarget = CreateTarget(_edgeStrip.Handle);
        if (DesktopShellClipboard.AddClipboardFormatListener(_window.Handle) == 0)
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
    }

    private FileDropTarget CreateTarget(nint handle) =>
        new(handle, () => !_outgoing && !_hidden, Stage, (bool over) =>
        {
            if (_over == over) return;
            _over = over;
            if (!_disposed && !_hidden) Draw();
        }, allowed => allowed & 1, AppLog.WindowProcedureFailed, null, null,
            paths => paths.All(Path.IsPathFullyQualified), null);

    private void PositionDropStrip()
    {
        if (!Incoming || _edgeStrip == null) return;
        var bounds = DropBounds;
        Win32.SetWindowPos(_edgeStrip.Handle, -1, _x + bounds.Left, _y, bounds.Width, bounds.Top, 0x50);
    }

    private void DisposeShelf()
    {
        if (Incoming) EndIncoming();
        DesktopShellClipboard.RemoveClipboardFormatListener(_window.Handle);
        _dragWatch?.Dispose();
        _edgeTarget?.Dispose();
        _edgeStrip?.Dispose();
        _target?.Dispose();
        _clipboard.Dispose();
        _shelf.Clear();
    }

    private async Task RecordClipboardAsync()
    {
        uint sequence = DesktopShellClipboard.GetClipboardSequenceNumber();
        int version = ++_version;
        // Keep the file in place instead of adding our own path as a second, plain-text row.
        if (sequence == _pathCopySequence) return;
        try
        {
            // Let the source finish OleSetClipboard/OleFlushClipboard before requesting delayed formats.
            await Task.Delay(45);
            if (_disposed || version != _version) return;
            var snapshot = await Task.Run(() => DesktopShellClipboard.ReadShelf(sequence));
            if (_disposed || version != _version || sequence != DesktopShellClipboard.GetClipboardSequenceNumber()) return;
            _shelf.ClipboardChanged(snapshot.Paths, snapshot.Text);
            RefreshShelf(true, snapshot.Paths.Length != 0);
            if (!_hidden && Form == IslandForm.Sliver && !_interaction.Dwelling && _shelf.Items.Any(i => i.Current))
            {
                Glow(true);
                Win32.SetTimer(_window.Handle, FeedbackTimer, 190, 0);
            }
        }
        catch (Exception error) { AppLog.WindowProcedureFailed(error); }
    }

    private void RefreshShelf(bool first = false, bool receivedFiles = false)
    {
        var before = Form;
        _interaction.UpdateFiles(_shelf.Items.Any(item => item.IsFile), receivedFiles);
        if (_shelf.Items.Count == 0) _fileKinds.Clear();
        _offset = first ? 0 : Math.Clamp(_offset, 0, _shelf.Items.Count - RowCount);
        _hoverRow = -1;
        if (_hidden) return;
        if (before != Form || (Form == IslandForm.Panel && _panelBottom != PanelBottom))
        {
            Transition();
            return;
        }
        if (Form == IslandForm.Sliver) return;
        Draw();
        if (Form == IslandForm.Panel) _ = CheckFilesAsync();
    }

    private async Task CheckFilesAsync()
    {
        try { await UpdateFileKindsAsync(++_fileRevision); }
        catch (Exception error) { AppLog.WindowProcedureFailed(error); }
    }

    private async Task UpdateFileKindsAsync(int revision)
    {
        var paths = _shelf.Items.Skip(_offset).Take(VisibleRows).Where(i => i.IsFile).Select(i => i.Value).ToArray();
        if (paths.Length == 0) return;
        var kinds = await Task.Run(() => paths.Select(path =>
            Directory.Exists(path) ? "文件夹" : File.Exists(path) ? "文件" : "路径失效").ToArray());
        if (_disposed || _hidden || revision != _fileRevision || Form != IslandForm.Panel) return;
        _fileKinds.Clear();
        for (int i = 0; i < paths.Length; i++) _fileKinds[paths[i]] = kinds[i];
        DrawPanel();
    }

    public void NotifyDesktopDrag(bool started) =>
        Win32.PostMessage(_window.Handle, started ? DragStarted : DragEnded, 0, 0);

    private bool ButtonHeld(int button) => _input?.IsButtonHeld(button) ?? Win32.GetAsyncKeyState(button) < 0;

    private void BeginIncoming()
    {
        // SysDragImage is a start signal only. Shell hides or replaces it over non-drop targets.
        if (Incoming || _outgoing || Win32.GetAsyncKeyState(0x1B) < 0) return;
        if (ButtonHeld(DesktopMouse.LeftButton)) _dragButton = DesktopMouse.LeftButton;
        else if (ButtonHeld(DesktopMouse.RightButton)) _dragButton = DesktopMouse.RightButton;
        else return;
        if (_hidden)
        {
            RefreshScene();
            if (_hidden)
            {
                _dragButton = 0;
                return;
            }
        }
        PositionDropStrip();
        _dropExpanded = Win32.GetCursorPos(out var point) != 0 &&
            Contains(ApproachZone, point.X - _x, point.Y - _y);
        Win32.KillTimer(_window.Handle, InteractionTimer);
        _feedback = null;
        _interaction.Close();
        _input?.WatchDragEscape(_window.Handle, DragEnded);
        Win32.SetTimer(_window.Handle, DragTimer, 40, 0);
        Transition();
    }

    private void FinishIncoming()
    {
        if (!Incoming) return;
        EndIncoming();
        RefreshScene();
        Transition();
    }

    private void EndIncoming()
    {
        _input?.WatchDragEscape(0, 0);
        Win32.KillTimer(_window.Handle, DragTimer);
        if (_edgeStrip != null) Win32.ShowWindow(_edgeStrip.Handle, 0);
        _over = _dropExpanded = false;
        _dragButton = 0;
    }

    private void Stage(string[] paths)
    {
        if (_disposed) return;
        EndIncoming();
        _shelf.Stage(paths);
        _interaction.UpdateFiles(_shelf.Items.Any(item => item.IsFile), receivedFiles: true);
        _offset = 0;
        RefreshScene();
        if (_hidden) return;
        _feedback = $"已暂存 {paths.Length} 项";
        _interaction.Complete(Environment.TickCount64);
        Transition();
        Win32.SetTimer(_window.Handle, FeedbackTimer, 1100, 0);
    }

    private int RowAt(nint lp)
    {
        if (Form == IslandForm.Panel)
            for (int i = 0; i < RowCount; i++)
                if (Contains(Row(i), (short)lp, (short)(lp >> 16))) return i;
        return -1;
    }

    private ShelfItem? ItemAt(nint lp)
    {
        int row = RowAt(lp);
        return row >= 0 ? _shelf.Items[_offset + row] : null;
    }

    private void Scroll(int delta)
    {
        if (_pressed != Button.None) return;
        _wheel += delta;
        int old = _offset;
        _offset = Math.Clamp(old - _wheel / 120, 0, _shelf.Items.Count - RowCount);
        _wheel %= 120;
        if (old != _offset) RefreshShelf();
    }

    private void Activate(Button button, nint lp)
    {
        if (button == Button.Clear)
        {
            _version++;
            _shelf.Clear();
            RefreshShelf(true);
        }
        else if (_downItem is { } item && ReferenceEquals(item, ItemAt(lp)))
        {
            if (button == Button.Remove)
            {
                _shelf.Remove(item);
                if (item.IsFile) _fileKinds.Remove(item.Value);
                RefreshShelf();
            }
            else if (button == Button.CopyPath) CopyPath(item.Value);
            else Transfer(item, false);
        }
    }

    private void CopyPath(string path)
    {
        try
        {
            DesktopShellClipboard.SetText(_window.Handle, path);
            _pathCopySequence = DesktopShellClipboard.GetClipboardSequenceNumber();
            _shelf.ClipboardChanged([], null);
            _feedback = "路径已复制";
        }
        catch (Exception error)
        {
            AppLog.WindowProcedureFailed(error);
            _feedback = "复制失败";
        }
        DrawPanel();
        Win32.SetTimer(_window.Handle, FeedbackTimer, 1100, 0);
    }

    private void Transfer(ShelfItem item, bool drag)
    {
        try
        {
            if (item.IsFile && !Path.Exists(item.Value))
            {
                _fileKinds[item.Value] = "路径失效";
                DrawPanel();
                return;
            }
            if (!drag)
            {
                if (item.IsFile) _clipboard.CopyFile(_window.Handle, item.Value);
                else DesktopShellClipboard.SetText(_window.Handle, item.Value);
                return;
            }

            _outgoing = true;
            _interaction.Close();
            Transition();
            DesktopShellClipboard.DragShelfItem(_window.Handle, item.Value, item.IsFile, () => _disposed || _hidden);
        }
        catch (Exception error)
        {
            AppLog.WindowProcedureFailed(error);
            if (_disposed || _hidden) return;
            if (drag) _interaction.Complete(Environment.TickCount64);
            _feedback = drag ? "拖出失败" : "复制失败";
            Win32.SetTimer(_window.Handle, FeedbackTimer, 1500, 0);
            if (drag) Transition();
            else Draw();
        }
        finally
        {
            _outgoing = false;
            if (!_disposed && !_hidden) Observe();
        }
    }
}
