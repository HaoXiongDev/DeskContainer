using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    private sealed record DesktopPressState(DesktopIconLayer Layer, GridPoint Origin, DesktopIconCell Item,
        bool Toggle, bool Extend, bool DeferredSelect, HashSet<string> Baseline, string? Focus, string? Anchor);
    private sealed record DesktopMove(string[] Names, string Anchor, GridPoint Grab, int Generation);
    private sealed record DesktopDrop(Guid? Group, string? Before, Win32.Point Point);

    private DesktopPressState? _desktopPress;
    private LayoutRect? _desktopMarquee;
    private bool _desktopDragging;
    private nint _desktopDragData;
    private DesktopMove? _desktopMove;
    string[]? IGroupWindowActions.DraggedDesktopNames => _desktopMove?.Names;
    private DesktopDrop? _desktopDrop;
    private readonly DesktopShellClipboard _desktopClipboard = new();
    private nint _desktopFocus;
    private string? _desktopHover;
    private readonly HashSet<string> _desktopCut = new(DesktopNames);
    private static readonly IReadOnlySet<string> EmptyDesktopSelection = new HashSet<string>(DesktopNames);
    private int _desktopWheelDelta;

    public bool HasDesktopFocus => _desktopFocus != 0 && Win32.GetForegroundWindow() == _desktopFocus;
    public bool IsDesktopHovered(string name) => !_desktopDragging && DesktopNames.Equals(name, _desktopHover);
    public bool IsDesktopCut(string name) => _desktopCut.Contains(name);

    public void DesktopHover(DesktopIconLayer layer, Win32.Point? point)
    {
        string? previous = _desktopHover;
        _desktopHover = point is { } pointer && !_menuOpen ? DesktopHit(layer, pointer.ToLayout()).Name : null;
        layer.SetToolTipTarget(Busy || _menuOpen ? null : _desktopHover);
        if (DesktopNames.Equals(previous, _desktopHover)) return;
        foreach (var affected in _desktopLayers)
            if (affected == layer || _desktopSelection.Cells.Any(cell => DesktopNames.Equals(cell.Name, previous) &&
                affected.Monitor.WorkArea.Contains(cell.Bounds.Center)))
                RedrawDesktopLayer(affected);
    }

    private void ClearDesktopCut()
    {
        if (_desktopCut.Count == 0) return;
        _desktopCut.Clear();
        RedrawDesktop();
    }

    private DesktopIconCell DesktopHit(DesktopIconLayer layer, GridPoint point)
    {
        if (!layer.Monitor.WorkArea.Contains(point)) return default;
        DesktopIconCell hit = default;
        foreach (var cell in _desktopSelection.Cells)
        {
            if (!layer.IsItemHit(cell, point)) continue;
            hit = cell;
            // The focused selection can paint its expanded caption over the next row.
            if (DesktopNames.Equals(cell.Name, _desktopSelection.Focus) && _desktopSelection.Contains(cell.Name) && HasDesktopFocus)
                break;
        }
        return hit;
    }

    public void DesktopPress(DesktopIconLayer layer, Win32.Point point)
    {
        if (!CanEdit || _menuOpen) return;
        var position = point.ToLayout();
        var hit = DesktopHit(layer, position);
        string? name = hit.Name;
        bool control = Win32.GetKeyState(0x11) < 0, shift = Win32.GetKeyState(0x10) < 0;
        var baseline = _desktopSelection.Selected.ToHashSet(DesktopNames);
        string? focus = _desktopSelection.Focus, anchor = _desktopSelection.Anchor;
        // Defer deselection until release so Ctrl+drag can still start on a selected item.
        bool defer = name is not null && !shift && _desktopSelection.Contains(name);
        if (name is not null)
        {
            if (defer) _desktopSelection.ContextTarget(name);
            else _desktopSelection.Point(name, control, shift);
        }
        else if (!control && !shift) _desktopSelection.Clear();

        _desktopFocus = Win32.GetForegroundWindow() == layer.Handle ? layer.Handle : 0;
        _desktopPress = new(layer, position, hit, control, shift, defer, baseline, focus, anchor);
        Win32.SetCapture(layer.Handle);
        // Always poll the primary button. Another window can hold the capture, and a swallowed release must
        // not leave the gesture (and with it the host busy state) stuck so later group drags are refused.
        if (!_desktopCaptureTimer)
            _desktopCaptureTimer = Win32.SetTimer(Handle, DesktopCaptureTimer, 16, 0) != 0;
        RedrawDesktop();
    }

    public void DesktopMotion(Win32.Point pointer)
    {
        if (_desktopPress is not { } press || !TakeoverCanInteract) return;
        int dx = pointer.X - press.Origin.X, dy = pointer.Y - press.Origin.Y;
        if (_desktopMarquee is null &&
            !DesktopMouse.IsOutsideDragArea(press.Origin.ToWin32(), pointer, press.Layer.Monitor.Dpi)) return;

        if (press.Item.Name is { } name)
        {
            var bounds = press.Item.Bounds;
            CancelDesktopGesture();
            if (!_desktopSelection.Contains(name)) return;
            var monitor = DesktopMonitorAt(bounds.Center);
            int size = GetLooseIconMetrics(monitor.Dpi).Geometry.IconSize;
            var iconBounds = GroupItemGrid.IconBounds(bounds.ToWin32(), size, GroupItemGrid.IconLayoutStyle.Desktop.TopOffset);
            StartDesktopDrag(_desktopSelection.Selected, name, new(press.Origin.X - bounds.Left, press.Origin.Y - bounds.Top),
                new(FindLooseVisual(name, size), iconBounds, press.Origin.ToWin32(), bounds.ToWin32()));
            return;
        }

        var box = new LayoutRect(Math.Min(press.Origin.X, pointer.X), Math.Min(press.Origin.Y, pointer.Y),
            Math.Abs(dx) + 1, Math.Abs(dy) + 1);
        if (_desktopMarquee == box) return;

        var previous = _desktopMarquee;
        _desktopMarquee = box;
        bool changed = _desktopSelection.Marquee(box, press.Toggle || press.Extend ? press.Baseline : EmptyDesktopSelection, press.Toggle);
        foreach (var layer in _desktopLayers)
        {
            bool inside = box.Overlaps(layer.Monitor.WorkArea);
            if (changed) layer.UpdateSelection(_desktopSelection, box);
            else if (inside || previous?.Overlaps(layer.Monitor.WorkArea) == true)
                layer.UpdateMarquee(inside ? box : null);
        }
    }

    private const uint DesktopCaptureTimer = 4;
    private bool _desktopCaptureTimer;

    private void TickDesktopCapture()
    {
        if (_desktopPress is null)
        {
            Win32.KillTimer(Handle, DesktopCaptureTimer);
            _desktopCaptureTimer = false;
            return;
        }
        if (Win32.GetAsyncKeyState(DesktopMouse.PrimaryVirtualKey) >= 0)
            DesktopRelease(Win32.GetCursorPos(out var release) != 0 ? release : null);
        else if (Win32.GetCursorPos(out var point) != 0) DesktopMotion(point);
    }

    public void DesktopRelease(Win32.Point? point = null)
    {
        if (_desktopMarquee.HasValue && point is { } end) DesktopMotion(end);
        if (_desktopPress is { DeferredSelect: true, Item.Name: { } name } press &&
            (point is null || DesktopNames.Equals(name, DesktopHit(press.Layer, point.Value.ToLayout()).Name)))
            _desktopSelection.Point(name, press.Toggle, false);
        CancelDesktopGesture();
    }

    public void CancelDesktopGesture(bool cancelMarquee = false)
    {
        var previous = _desktopPress;
        bool redraw = _desktopMarquee.HasValue;
        if (cancelMarquee && redraw && previous is not null)
            _desktopSelection.Restore(previous.Baseline, previous.Focus, previous.Anchor);
        _desktopPress = null;
        _desktopMarquee = null;
        if (previous is not null)
        {
            Win32.KillTimer(Handle, DesktopCaptureTimer);
            _desktopCaptureTimer = false;
        }
        if (previous is not null && Win32.GetCapture() == previous.Layer.Handle) Win32.ReleaseCapture();
        if (redraw || previous?.DeferredSelect == true) RedrawDesktop();
    }

    public void DesktopDoubleClick(DesktopIconLayer layer, Win32.Point point)
    {
        CancelDesktopGesture();
        if (CanEdit && DesktopHit(layer, point.ToLayout()).Name is { } name)
            OpenItems([name], layer.Handle);
    }

    private void FocusDesktop(DesktopIconLayer layer)
    {
        _desktopFocus = layer.Handle;
        Win32.SetForegroundWindow(layer.Handle);
        PlaceGroupsAboveDesktop();
    }

    public void DesktopActivationChanged(DesktopIconLayer layer, bool active)
    {
        if (active) _desktopFocus = layer.Handle;
        else if (_desktopFocus == layer.Handle) _desktopFocus = 0;
        RequestDesktopRedraw();
    }

    public void RequestDesktopRedraw() => Win32.PostMessage(Handle, DesktopFocusMessage, 0, 0);

    public bool DesktopSystemKey(int key, bool alt)
    {
        if (key != 0x0D || !alt || !CanEdit) return false;
        RunDesktopVerb(_desktopSelection.Selected, "properties");
        return true;
    }

    public bool DesktopKey(DesktopIconLayer layer, int key)
    {
        if (!TakeoverCanInteract || _menuOpen) return false;
        if (key == 0x1B)
        {
            if (_desktopPress is not null) CancelDesktopGesture(cancelMarquee: true);
            else
            {
                _desktopSelection.Clear();
                RedrawDesktop();
            }
            return true;
        }
        if (Busy) return false;

        bool control = Win32.GetKeyState(0x11) < 0, shift = Win32.GetKeyState(0x10) < 0;
        switch (key)
        {
            case 0x25: _desktopSelection.Navigate(-1, 0, control, shift); break;
            case 0x26: _desktopSelection.Navigate(0, -1, control, shift); break;
            case 0x27: _desktopSelection.Navigate(1, 0, control, shift); break;
            case 0x28: _desktopSelection.Navigate(0, 1, control, shift); break;
            case 0x24: _desktopSelection.NavigateToEdge(last: false, control, shift); break;
            case 0x23: _desktopSelection.NavigateToEdge(last: true, control, shift); break;
            case 0x41 when control: _desktopSelection.All(); break;
            case 0x20: _desktopSelection.ToggleFocus(); break;
            case 0x43 when control && shift: CopyDesktopPaths(layer); return true;
            case 0x43 when control: RunDesktopVerb(_desktopSelection.Selected, "copy"); return true;
            case 0x4E when control && shift: CreateDesktopFolder(layer); return true;
            case 0x58 when control: RunDesktopVerb(_desktopSelection.Selected, "cut"); return true;
            case 0x56 when control && !shift: PasteDesktopFiles(); return true;
            case 0x2E: RunDesktopVerb(_desktopSelection.Selected, "delete", permanent: shift); return true;
            case 0x71 when CanRenameDesktopBatch(_desktopSelection.Selected):
                Win32.GetCursorPos(out var renamePoint);
                RenameDesktopBatch(_desktopSelection.Selected, layer.Handle, renamePoint);
                return true;
            case 0x71 when _desktopSelection.Focus is { } rename: RenameDesktopFile(rename); return true;
            case 0x74: RunOperation(() => RefreshTakeover(reload: true, refreshView: true)); return true;
            case 0x0D:
                var names = _desktopSelection.Selected;
                if (names.Length == 0 && _desktopSelection.Focus is { } open) names = [open];
                if (names.Length != 0) OpenItems(names, layer.Handle);
                return true;
            case 0x5D:
            case 0x79 when shift:
                var cell = _desktopSelection.Cells.FirstOrDefault(cell => DesktopNames.Equals(cell.Name, _desktopSelection.Focus));
                var point = cell.Name is null ? layer.Monitor.WorkArea.Center : cell.Bounds.Center;
                DesktopContext(layer, point.ToWin32(), keyboard: true);
                return true;
            default: return false;
        }
        RedrawDesktop();
        return true;
    }

    private void ResizeLooseIcons(int size) => RunOperation(async () =>
    {
        var next = LayoutStore.Copy(_layout);
        next.LooseIconSizeDip = size;
        Commit(next);
        await RefreshTakeover(reload: true);
    });

    public void DesktopZoom(int delta)
    {
        if (!TakeoverCanInteract || ReadOnly || _menuOpen || _closing || _closeRequested) return;
        _desktopWheelDelta += delta;
        ApplyDesktopZoom();
    }

    private void ApplyDesktopZoom()
    {
        int steps = _desktopWheelDelta / 120; // WHEEL_DELTA
        if (steps == 0 || !CanEdit || _menuOpen) return;
        _desktopWheelDelta %= 120;
        int size = _layout.LooseIconSizeDip ?? _nativeDesktopMetrics.IconSizeDip;
        int resized = Math.Clamp(size + steps * 8, 16, 256);
        if (resized != size) ResizeLooseIcons(resized);
    }

    private static DesktopShellSession OpenCurrentDesktop(DesktopIconViewState expected)
    {
        var session = DesktopShellSession.Open();
        try
        {
            if (session.ReadIconViewState() is { } current && SameView(expected, current)) return session;
            throw new InvalidOperationException("Explorer 桌面视图正在重新连接。");
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private static ReadOnlyMemory<byte>[] SelectionIds(TakeoverRead read, string[] names) =>
        names.Select(name => read.Items[name].DesktopIdList).ToArray();

    private void RunDesktopVerb(string[] names, string verb, bool permanent = false)
    {
        if (names.Length == 0) return;
        RunOperation(() =>
        {
            nint owner = _desktopLayers.FirstOrDefault(layer => layer.Handle == _desktopFocus)?.Handle ?? MenuWindow.Handle;
            var read = _takeoverRead!;
            using var session = OpenCurrentDesktop(read.View);
            var ids = SelectionIds(read, names);
            if (verb is "copy" or "cut")
            {
                session.CopySelection(names, owner, _desktopClipboard, cut: verb == "cut", expectedIds: ids);
                _desktopCut.Clear();
                if (verb == "cut") _desktopCut.UnionWith(names);
                RedrawDesktop();
                return Task.CompletedTask;
            }
            if (verb == "properties")
            {
                using var menu = session.CreateMenu(names, owner, ids);
                menu.InvokeVerb(verb, owner);
                return Task.CompletedTask;
            }
            session.DeleteSelection(names, owner, permanent, ids);
            _nextTakeoverRead = 0;
            return Task.CompletedTask;
        });
    }

    private void RenameDesktopFile(string path, Win32.Point? origin = null, Win32.Rect? renameAnchor = null, nint source = 0)
    {
        RunOperation(async () =>
        {
            int generation = _takeoverGeneration;
            var cell = _desktopSelection.Cells.FirstOrDefault(cell => DesktopNames.Equals(cell.Name, path));
            Win32.GetCursorPos(out var cursor);
            var point = origin ?? cursor;
            var bounds = renameAnchor ?? (cell.Name is not null ? DesktopLabelAnchor(cell) : new Win32.Rect(point.X, point.Y, 1, 1));
            bool fileSystem = Path.IsPathFullyQualified(path);
            bool directory = fileSystem && Directory.Exists(path);
            string initial = fileSystem ? Path.GetFileName(path) : FindLooseVisual(path, 0)?.DisplayName ?? path;
            string extension = directory ? "" : Path.GetExtension(initial);
            string protectedExtension = extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".url", StringComparison.OrdinalIgnoreCase) ? extension : "";
            if (protectedExtension.Length != 0) initial = initial[..^protectedExtension.Length];
            nint owner = source != 0 ? source :
                _desktopLayers.FirstOrDefault(layer => layer.Handle == _desktopFocus)?.Handle ?? MenuWindow.Handle;
            if (DesktopFileRename.Show(initial, bounds,
                selectWholeName: directory || !fileSystem || protectedExtension.Length != 0, owner) is not { } name ||
                string.Equals(name, initial, StringComparison.Ordinal) || generation != _takeoverGeneration) return;
            if (fileSystem)
            {
                if (!name.EndsWith(protectedExtension, StringComparison.OrdinalIgnoreCase)) name += protectedExtension;
                if (!DesktopShellSession.RenameFile(path, name, owner)) return;
                QueueDesktopRename(path, Path.Combine(Path.GetDirectoryName(path)!, name));
            }
            else
            {
                using var session = OpenCurrentDesktop(_takeoverRead!.View);
                if (session.RenameShellItem(path, name, owner) is { } renamed) QueueDesktopRename(path, renamed);
            }
            await RefreshTakeover(reload: true, refreshView: true);
        });
    }

    private Win32.Rect DesktopLabelAnchor(DesktopIconCell cell)
    {
        var monitor = DesktopMonitorAt(cell.Bounds.Center);
        var metrics = GetLooseIconMetrics(monitor.Dpi);
        int top = cell.Bounds.Top + metrics.Geometry.IconSize + GroupItemGrid.IconLayoutStyle.Desktop.CaptionOffset;
        return new(cell.Bounds.Left, top, cell.Bounds.Width, metrics.Font.LineHeight);
    }

    public bool UseDesktopOleDrag => TakeoverCanInteract;

    internal void DesktopRightDrag(DesktopIconLayer layer, Win32.Point start)
    {
        if (!CanEdit || _menuOpen || DesktopHit(layer, start.ToLayout()) is not { Name: { } name } cell) return;
        _desktopSelection.ContextTarget(name);
        RedrawDesktop();
        var bounds = cell.Bounds;
        var monitor = DesktopMonitorAt(bounds.Center);
        int size = GetLooseIconMetrics(monitor.Dpi).Geometry.IconSize;
        var icon = GroupItemGrid.IconBounds(bounds.ToWin32(), size, GroupItemGrid.IconLayoutStyle.Desktop.TopOffset);
        StartDesktopDrag(_desktopSelection.Selected, name, new(start.X - bounds.Left, start.Y - bounds.Top),
            new(FindLooseVisual(name, size), icon, start, bounds.ToWin32()), rightButton: true);
    }

    public void DragGroupItem(string name, DragIcon icon)
    {
        if (UseDesktopOleDrag && _takeoverRead?.Items.ContainsKey(name) == true)
            StartDesktopDrag([name], name, default, icon, fromDesktop: false);
    }

    private void StartDesktopDrag(string[] names, string anchor, GridPoint grab, DragIcon icon, bool rightButton = false, bool fromDesktop = true)
    {
        if (!CanEdit || _takeoverRead is not { } read) return;
        int generation = _takeoverGeneration;
        _desktopDragging = true;
        _desktopMove = new(names, anchor, grab, generation);
        DesktopDrop? accepted = null;
        bool Cancelled() => generation != _takeoverGeneration || !TakeoverCanInteract || _resetShell || _closeRequested;
        void SetData(nint data)
        {
            _desktopDragData = data;
            if (data == 0) return;
            try { InitializeDesktopDragImage(data, anchor, icon, fromDesktop); }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or
                System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
            {
                AppLog.Write("WARN", "无法初始化 Windows Shell 拖放图像。", error);
            }
        }
        try
        {
            var ids = SelectionIds(read, names);
            uint effect;
            if (DesktopShellSession.TryDragCachedSelection(ids, MenuWindow.Handle, Cancelled, SetData, rightButton) is { } cachedEffect)
            {
                effect = cachedEffect;
            }
            else
            {
                using var session = OpenCurrentDesktop(read.View);
                effect = session.DragSelection(names, MenuWindow.Handle, Cancelled, SetData, ids, rightButton);
            }
            if (effect != 0)
            {
                accepted = _desktopDrop;
                if (accepted is null) _nextTakeoverRead = 0;
            }
        }
        catch (Exception error) { SetStatus("无法拖动当前桌面选区。", notify: true, exception: error); }
        finally
        {
            bool localDrop = _desktopDrop is not null;
            _desktopDragData = 0;
            _desktopMove = null;
            _desktopDrop = null;
            _desktopDragging = false;
            if (!localDrop) PlaceGroupsAboveDesktop();
            if (_closeRequested) TryClose();
        }

        if (accepted is { } drop && generation == _takeoverGeneration && CanEdit)
            RunOperation(() => CommitDesktopDrop(names, anchor, grab, drop, icon), invalidateGroups: drop.Group.HasValue);
    }

    private void InitializeDesktopDragImage(nint data, string anchor, DragIcon icon, bool fromDesktop)
    {
        if (icon.Cell.Width <= 0 || icon.Bounds.Height <= 0) return;
        uint dpi = DesktopMonitorAt(icon.Origin.ToLayout()).Dpi;
        var font = GetItemFont(dpi);
        var style = fromDesktop
            ? GroupItemGrid.IconLayoutStyle.Desktop
            : GroupItemGrid.IconLayoutStyle.ForGroup(value => LayoutScale.ToPixels(value, dpi));
        int margin = style.CaptionSidePadding;
        int gap = style.CaptionOffset - style.TopOffset;
        int shadow = LayoutScale.ToPixels(1, dpi);
        int lines = _desktopMove is { } move && _desktopSelection.Contains(move.Anchor) ? 4 : 2;
        var caption = new Win32.Rect(icon.Cell.Left + margin, icon.Bounds.Bottom + gap,
            Math.Max(1, icon.Cell.Width - 2 * margin), lines * font.LineHeight);
        var artwork = new Win32.Rect(icon.Cell.Left, icon.Bounds.Top, icon.Cell.Width,
            caption.Bottom + shadow - icon.Bounds.Top);
        ShellDragImage.InitializeSource(data, artwork, icon.Origin, (ink, origin) =>
        {
            if (icon.Visual is { } visual) ink.DrawIcon(visual, Relative(icon.Bounds, origin));
            ink.DrawText(icon.Visual?.DisplayName ?? Path.GetFileName(anchor), Relative(caption, origin), font.PixelSize, font.Weight,
                0xFFFFFFFF, centered: true, wrap: true, shadow: shadow, family: font.Family, lineHeight: font.LineHeight);
        });

        static Win32.Rect Relative(Win32.Rect rect, Win32.Point origin) =>
            new(rect.Left - origin.X, rect.Top - origin.Y, rect.Width, rect.Height);
    }

    public uint? DesktopDropEffect(nint data, uint allowed)
    {
        if (!TakeoverCanInteract || _resetShell) return 0;
        if (!_desktopDragging || !DesktopDropTarget.SameData(data, _desktopDragData)) return null;
        return _desktopMove?.Generation == _takeoverGeneration && !_resetShell && TakeoverCanInteract
            ? allowed & 2 : 0;
    }

    public string? DesktopDropItemAt(DesktopIconLayer layer, Win32.Point point)
    {
        string? name = DesktopHit(layer, point.ToLayout()).Name;
        return name is not null && _desktopMove?.Names.Contains(name, DesktopNames) != true ? name : null;
    }

    private int _activeDesktopDrops;

    public Action<bool> BeginDesktopTransfer(Win32.Point point, string[] names)
    {
        RememberDesktopPlacement(point, names, renameNewItem: false);
        var placement = _pendingDesktopPlacement;
        _activeDesktopDrops++;
        return accepted =>
        {
            _activeDesktopDrops--;
            if (placement is not null && ReferenceEquals(placement, _pendingDesktopPlacement))
                _pendingDesktopPlacement = accepted ? placement with { Expires = Environment.TickCount64 + 60_000 } : null;
            if (_closeRequested) TryClose();
            else ScheduleTransferRefresh();
        };
    }

    public void DesktopExternalDrop(Win32.Point point, string[] names)
    {
        // Virtual drags, including web links, can provide content without a source file path.
        RememberDesktopPlacement(point, names.Length == 0 ? null : names, renameNewItem: false);
        ScheduleTransferRefresh();
    }

    public bool CanAcceptGroupFiles(string[] names) =>
        _takeoverRead is { } read && names.All(read.Items.ContainsKey);

    public bool AcceptDesktopDrop(nint data, Win32.Point point) => AcceptGroupDrop(data, null, point);

    public bool AcceptGroupDrop(nint data, GroupWindow? group, Win32.Point point)
    {
        if (DesktopDropEffect(data, 7) is not > 0 || _desktopMove is not { } move ||
            _takeoverRead is not { } read || move.Names.Any(name => !read.Items.ContainsKey(name))) return false;
        if (group is null && _layout.AutoArrangeLooseIcons && move.Names.All(name =>
            _desktopSelection.Cells.Any(cell => DesktopNames.Equals(cell.Name, name)))) return false;
        _desktopDrop = new(group?.Group.Id, group?.InsertBeforeAt(point), point);
        return true;
    }

    private async Task CommitDesktopDrop(string[] names, string anchor, GridPoint grab, DesktopDrop drop, DragIcon icon)
    {
        var next = LayoutStore.Copy(_layout);
        var moving = names.ToHashSet(DesktopNames);
        if (drop.Group is Guid id)
        {
            var group = next.Groups.FirstOrDefault(group => group.Id == id);
            if (group is null || drop.Before is { } before && moving.Contains(before)) return;
            foreach (string name in names) DesktopTakeoverLayout.AddReference(next, group, name);
            group.Members.RemoveAll(moving.Contains);
            int index = group.Members.FindIndex(name => DesktopNames.Equals(name, drop.Before));
            group.Members.InsertRange(index < 0 ? group.Members.Count : index, names);
            Commit(next);
            _groups.FirstOrDefault(window => window.Group.Id == id)?.AnimateDrop(drop.Point, names);
        }
        else
        {
            bool removedFromGroup = false;
            foreach (var group in next.Groups)
                removedFromGroup |= group.Members.RemoveAll(moving.Contains) > 0;
            StoreLooseDrop(next, names, anchor, drop.Point, grab, icon);
            if (!removedFromGroup)
            {
                if (ReadOnly) throw new InvalidOperationException(_store.Notice);
                _layout = next;
                if (_takeoverActive) RenderDesktopLayers();
                QueueLayoutSave(next);
            }
            else
            {
                Commit(next);
            }
        }
        bool needsVisualRefresh = drop.Group is Guid
            ? names.Any(name => FindVisual(name) is null)
            : names.Any(name => _looseCatalogs.Values.All(catalog => catalog.Find(name) is null));
        if (needsVisualRefresh) await RefreshItems();
    }
}
