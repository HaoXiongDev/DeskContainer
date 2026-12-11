using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    private sealed record DesktopPressState(DesktopIconLayer Layer, GridPoint Origin, string? Item,
        bool Toggle, bool Extend, bool DeferredSelect, HashSet<string> Baseline, string? Focus, string? Anchor);
    private sealed record DesktopMove(string[] Names, string Anchor, GridPoint Grab, int Generation);
    private sealed record DesktopDrop(Guid? Group, string? Before, Win32.Point Point);

    private DesktopPressState? _desktopPress;
    private LayoutRect? _desktopMarquee;
    private LayoutRect? _paintedMarquee;
    private bool _desktopDragging;
    private nint _desktopDragData;
    private DesktopMove? _desktopMove;
    private DesktopDrop? _desktopDrop;
    private DesktopShellMenu? _shellMenu;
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
        _desktopHover = point is { } pointer && !_menuOpen ? DesktopHit(pointer.ToLayout()).Name : null;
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

    private DesktopIconCell DesktopHit(GridPoint point) => _desktopSelection.Cells.LastOrDefault(cell => cell.Bounds.Contains(point));

    public void DesktopPress(DesktopIconLayer layer, Win32.Point point)
    {
        if (!CanEdit || _menuOpen) return;
        var position = point.ToLayout();
        string? name = DesktopHit(position).Name;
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
        _desktopPress = new(layer, position, name, control, shift, defer, baseline, focus, anchor);
        Win32.SetCapture(layer.Handle);
        if (!HasDesktopFocus || Win32.GetCapture() != layer.Handle) Win32.SetTimer(Handle, DesktopCaptureTimer, 16, 0);
        RedrawDesktop();
    }

    public void DesktopMotion(Win32.Point pointer)
    {
        if (_desktopPress is not { } press || !TakeoverCanInteract) return;
        int dx = pointer.X - press.Origin.X, dy = pointer.Y - press.Origin.Y;
        if (_desktopMarquee is null &&
            !DesktopMouse.IsOutsideDragArea(press.Origin.ToWin32(), pointer, press.Layer.Monitor.Dpi)) return;

        if (press.Item is { } name)
        {
            var bounds = DesktopHit(press.Origin).Bounds;
            CancelDesktopGesture();
            if (!_desktopSelection.Contains(name)) return;
            var monitor = DesktopMonitorAt(bounds.Center);
            int size = GetLooseIconMetrics(monitor.Dpi).Geometry.IconSize;
            var iconBounds = GroupItemGrid.IconBounds(bounds.ToWin32(), size, value => LayoutScale.ToPixels(value, monitor.Dpi));
            StartDesktopDrag(_desktopSelection.Selected, name, new(press.Origin.X - bounds.Left, press.Origin.Y - bounds.Top),
                new(FindLooseVisual(name, size), iconBounds, press.Origin.ToWin32(), bounds.ToWin32()));
            return;
        }

        _desktopMarquee = new(Math.Min(press.Origin.X, pointer.X), Math.Min(press.Origin.Y, pointer.Y),
            Math.Abs(dx) + 1, Math.Abs(dy) + 1);
        if (!_marqueeFramePending)
            _marqueeFramePending = Win32.SetTimer(Handle, MarqueeTimer, 16, 0) != 0;
        if (!_marqueeFramePending) RenderMarquee();
    }

    private const uint MarqueeTimer = 3;
    private const uint DesktopCaptureTimer = 4;
    private bool _marqueeFramePending;

    private void TickDesktopCapture()
    {
        if (_desktopPress is null)
        {
            Win32.KillTimer(Handle, DesktopCaptureTimer);
            return;
        }
        if (Win32.GetAsyncKeyState(DesktopMouse.PrimaryVirtualKey) >= 0)
            DesktopRelease(Win32.GetCursorPos(out var release) != 0 ? release : null);
        else if (Win32.GetCursorPos(out var point) != 0) DesktopMotion(point);
    }

    private void RenderMarquee()
    {
        Win32.KillTimer(Handle, MarqueeTimer);
        _marqueeFramePending = false;
        if (_desktopMarquee is not { } box || _desktopPress is not { } press) return;
        _desktopSelection.Marquee(box, press.Toggle || press.Extend ? press.Baseline : EmptyDesktopSelection, press.Toggle);
        foreach (var layer in _desktopLayers)
            if (box.Overlaps(layer.Monitor.WorkArea) || _paintedMarquee?.Overlaps(layer.Monitor.WorkArea) == true)
                RedrawDesktopLayer(layer);
        _paintedMarquee = box;
    }

    public void DesktopRelease(Win32.Point? point = null)
    {
        if (_desktopMarquee.HasValue && point is { } end) DesktopMotion(end);
        if (_marqueeFramePending) RenderMarquee();
        if (_desktopPress is { DeferredSelect: true, Item: { } name } press &&
            (point is null || DesktopNames.Equals(name, DesktopHit(point.Value.ToLayout()).Name)))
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
        _paintedMarquee = null;
        if (previous is not null) Win32.KillTimer(Handle, DesktopCaptureTimer);
        if (_marqueeFramePending)
        {
            Win32.KillTimer(Handle, MarqueeTimer);
            _marqueeFramePending = false;
        }
        if (previous is not null && Win32.GetCapture() == previous.Layer.Handle) Win32.ReleaseCapture();
        if (redraw || previous?.DeferredSelect == true) RedrawDesktop();
    }

    public void DesktopDoubleClick(DesktopIconLayer layer, Win32.Point point)
    {
        CancelDesktopGesture();
        if (CanEdit && DesktopHit(point.ToLayout()).Name is { } name)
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
            case 0x41 when control: _desktopSelection.All(); break;
            case 0x20: _desktopSelection.ToggleFocus(); break;
            case 0x43 when control: RunDesktopVerb(_desktopSelection.Selected, "copy"); return true;
            case 0x58 when control: RunDesktopVerb(_desktopSelection.Selected, "cut"); return true;
            case 0x56 when control: RunDesktopVerb([], "paste"); return true;
            case 0x2E: RunDesktopVerb(_desktopSelection.Selected, "delete", permanent: shift); return true;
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

    private NativeWindow MenuWindow => _menuWindow ??= new NativeWindow("DeskContainer.Menu", 0, 0x80,
        new(0, 0, 0, 0), 0, (message, wp, lp) => _shellMenu?.Forward(message, wp, lp), AppLog.WindowProcedureFailed);

    public void DesktopContext(DesktopIconLayer layer, Win32.Point point, bool keyboard)
    {
        if (!CanEdit || _menuOpen) return;
        string? name = keyboard ? _desktopSelection.Focus : DesktopHit(point.ToLayout()).Name;
        if (name is not null) _desktopSelection.ContextTarget(name);
        else _desktopSelection.Clear();
        string[] names = name is null ? [] : _desktopSelection.Selected;
        RedrawDesktop();
        ShowShellMenu(names, point, layer.Handle, layer);
    }

    public void ShowGroupItemMenu(GroupWindow source, string name, Win32.Point point)
    {
        if (CanEdit && TakeoverCanInteract) ShowShellMenu([name], point, source.Handle, renameAnchor: source.ItemLabelAnchor(point));
    }

    private void ShowShellMenu(string[] names, Win32.Point point, nint source, DesktopIconLayer? layer = null, Win32.Rect? renameAnchor = null)
    {
        _menuOpen = true;
        nint menu = 0;
        DesktopShellMenu? shellMenu = null;
        Action? local = null;
        var view = _takeoverRead!.View;
        try
        {
            nint owner = MenuWindow.Handle;
            Win32.SetWindowPos(owner, 0, point.X, point.Y, 0, 0, 0x215); // Keep the popup owner on the cursor monitor.
            using var session = OpenCurrentDesktop(view);
            shellMenu = session.CreateMenu(names, owner, SelectionIds(_takeoverRead!, names));
            _shellMenu = shellMenu;
            menu = Win32.CreatePopupMenu();
            if (menu == 0) throw new InvalidOperationException("无法创建桌面菜单。");
            shellMenu.Populate(menu, Win32.GetKeyState(0x10) < 0, allowRename: names.Length == 1);
            var actions = names.Length == 0 ? AddDesktopLayoutMenu(shellMenu, menu) : new Dictionary<uint, Action>();
            Win32.SetForegroundWindow(owner);
            uint command = Win32.TrackPopupMenuEx(menu, 0x102, point.X, point.Y, owner, 0);
            Win32.PostMessage(owner, 0, 0, 0);
            if (command == 0 || _resetShell || !TakeoverCanInteract) return;
            if (actions.TryGetValue(command, out var action)) local = action;
            else if (names.Length == 1 && shellMenu.IsRename(menu, command))
                local = () => RenameDesktopFile(names[0], point, renameAnchor, source);
            else
            {
                if (names.Length == 0 && shellMenu.IsNewItem(menu, command))
                    RememberDesktopPlacement(point, null);
                nint commandOwner = names.Length == 0 ? owner : source;
                if (commandOwner != owner) Win32.SetForegroundWindow(commandOwner);
                shellMenu.Invoke(command, commandOwner, point);
                _nextTakeoverRead = 0;
            }
        }
        catch (Exception error)
        {
            string message = names.Length > 1 ? "Windows 无法为整个选区提供此菜单或命令。" : "Windows 无法打开桌面 Shell 菜单。";
            SetStatus(message, notify: true, exception: error);
            Win32.MessageBox(MenuWindow.Handle, message, "DeskContainer", 0x30);
        }
        finally
        {
            _shellMenu = null;
            if (menu != 0) Win32.DestroyMenu(menu);
            shellMenu?.Dispose();
            _menuOpen = false;
            if (layer is not null && TakeoverCanInteract && Win32.GetForegroundWindow() == MenuWindow.Handle)
                FocusDesktop(layer);
            RedrawDesktop();
        }

        if (local is not null)
        {
            try { local(); }
            catch (Exception error) { SetStatus(error.Message, notify: true, exception: error); }
        }
    }

    private Dictionary<uint, Action> AddDesktopLayoutMenu(DesktopShellMenu shellMenu, nint menu)
    {
        shellMenu.RemoveLayoutCommands(menu);
        var actions = new Dictionary<uint, Action>();
        uint id = 0x7000;
        uint position = 0;
        int iconSize = _layout.LooseIconSizeDip ?? _nativeDesktopMetrics.IconSizeDip;
        AddSubmenu("查看", new (string, Action, bool)[]
        {
            ("大图标", () => ResizeLooseIcons(96), iconSize == 96),
            ("中等图标", () => ResizeLooseIcons(48), iconSize == 48),
            ("小图标", () => ResizeLooseIcons(32), iconSize == 32),
            ("对齐到网格", AlignDesktop, _layout.AlignLooseIcons),
        });
        AddSubmenu("排序方式", new (string, Action, bool)[]
        {
            ("名称", () => ArrangeDesktop(LooseDisplayName, StringComparer.CurrentCultureIgnoreCase), false),
            ("项目类型", () => ArrangeDesktop(cell => (Directory.Exists(cell.Name) ? 0 : 1,
                FindLooseVisual(cell.Name, 0)?.TypeName ?? Path.GetExtension(cell.Name), LooseDisplayName(cell))), false),
            ("大小", () => ArrangeDesktop(cell => ReadSortFileInfo(cell.Name, file => file.Length, 0L)), false),
            ("修改日期", () => ArrangeDesktop(cell => ReadSortFileInfo(cell.Name, file => file.LastWriteTimeUtc, DateTime.MinValue)), false),
        });
        actions.Add(id, () => RunOperation(() => RefreshTakeover(reload: true, refreshView: true)));
        Win32.InsertMenu(menu, position++, 0x400, id, "刷新桌面图标");
        Win32.InsertMenu(menu, position, 0xC00, 0, null);
        return actions;

        void AddSubmenu(string caption, IEnumerable<(string Label, Action Action, bool Checked)> items)
        {
            nint popup = Win32.CreatePopupMenu();
            if (popup == 0) throw new InvalidOperationException("无法创建桌面布局菜单。");
            if (Win32.InsertMenu(menu, position++, 0x410, (nuint)popup, caption) == 0)
            {
                Win32.DestroyMenu(popup);
                throw new InvalidOperationException("无法添加桌面布局菜单。");
            }
            foreach (var item in items)
            {
                Win32.AppendMenu(popup, item.Checked ? 8u : 0, id, item.Label);
                actions.Add(id++, item.Action);
            }
        }
    }

    private static T ReadSortFileInfo<T>(string name, Func<FileInfo, T> read, T fallback)
    {
        if (!Path.IsPathFullyQualified(name)) return fallback;
        try { return read(new FileInfo(name)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return fallback; }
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
        if (names.Length == 0 && verb != "paste") return;
        RunOperation(async () =>
        {
            nint owner = _desktopLayers.FirstOrDefault(layer => layer.Handle == _desktopFocus)?.Handle ?? MenuWindow.Handle;
            var read = _takeoverRead!;
            if (verb == "paste")
            {
                await _shell.Invoke(() =>
                {
                    using var desktop = OpenCurrentDesktop(read.View);
                    using var menu = desktop.CreateMenu([], owner);
                    menu.InvokeVerb("paste", owner);
                    return true;
                });
                _nextTakeoverRead = 0;
                return;
            }

            using var session = OpenCurrentDesktop(read.View);
            var ids = SelectionIds(read, names);
            if (verb is "copy" or "cut")
            {
                session.CopySelection(names, owner, _desktopClipboard, cut: verb == "cut", expectedIds: ids);
                _desktopCut.Clear();
                if (verb == "cut") _desktopCut.UnionWith(names);
                RedrawDesktop();
                return;
            }
            if (verb == "properties")
            {
                using var menu = session.CreateMenu(names, owner, ids);
                menu.InvokeVerb(verb, owner);
                return;
            }
            session.DeleteSelection(names, owner, permanent, ids);
            _nextTakeoverRead = 0;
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
        int top = cell.Bounds.Top + metrics.Geometry.IconSize + LayoutScale.ToPixels(4, monitor.Dpi);
        return new(cell.Bounds.Left, top, cell.Bounds.Width, metrics.Font.LineHeight);
    }

    public bool UseDesktopOleDrag => TakeoverCanInteract;

    public void DragGroupItem(string name, DragIcon icon)
    {
        if (UseDesktopOleDrag && _takeoverRead?.Items.ContainsKey(name) == true)
            StartDesktopDrag([name], name, default, icon);
    }

    private void StartDesktopDrag(string[] names, string anchor, GridPoint grab, DragIcon icon)
    {
        if (!CanEdit || _takeoverRead is not { } read) return;
        int generation = _takeoverGeneration;
        _desktopDragging = true;
        _desktopMove = new(names, anchor, grab, generation);
        DesktopDrop? accepted = null;
        try
        {
            using var session = OpenCurrentDesktop(read.View);
            uint effect = session.DragSelection(names, MenuWindow.Handle,
                () => generation != _takeoverGeneration || !TakeoverCanInteract || _resetShell || _closeRequested,
                data =>
                {
                    _desktopDragData = data;
                    if (data == 0 || icon.Visual is null) return;
                    try { InitializeDesktopDragImage(data, icon); }
                    catch (Exception error) when (error is System.Runtime.InteropServices.COMException or
                        System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        AppLog.Write("WARN", "无法初始化 Windows Shell 拖放图像。", error);
                    }
                }, SelectionIds(read, names));
            if (effect != 0)
            {
                accepted = _desktopDrop;
                _nextTakeoverRead = 0;
            }
        }
        catch (Exception error) { SetStatus("无法拖动当前桌面选区。", notify: true, exception: error); }
        finally
        {
            _desktopDragData = 0;
            _desktopMove = null;
            _desktopDrop = null;
            _desktopDragging = false;
            PlaceGroupsAboveDesktop();
            if (_closeRequested) TryClose();
        }

        if (accepted is { } drop && generation == _takeoverGeneration && CanEdit)
            RunOperation(() => CommitDesktopDrop(names, anchor, grab, drop, icon));
    }

    private void InitializeDesktopDragImage(nint data, DragIcon icon)
    {
        if (icon.Visual is not { } visual) return;
        uint dpi = DesktopMonitorAt(icon.Origin.ToLayout()).Dpi;
        var font = GetItemFont(dpi);
        int margin = LayoutScale.ToPixels(3, dpi);
        int gap = LayoutScale.ToPixels(2, dpi);
        int shadow = LayoutScale.ToPixels(1, dpi);
        int lines = _desktopMove is { } move && _desktopSelection.Contains(move.Anchor) ? 4 : 2;
        var caption = new Win32.Rect(icon.Cell.Left + margin, icon.Bounds.Bottom + gap,
            Math.Max(1, icon.Cell.Width - 2 * margin), lines * font.LineHeight);
        var artwork = new Win32.Rect(icon.Cell.Left, icon.Bounds.Top, icon.Cell.Width,
            caption.Bottom + shadow - icon.Bounds.Top);
        ShellDragImage.InitializeSource(data, artwork, icon.Origin, (ink, origin) =>
        {
            ink.DrawIcon(visual, Relative(icon.Bounds, origin));
            ink.DrawText(visual.DisplayName, Relative(caption, origin), font.PixelSize, font.Weight,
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

    public string? DesktopDropItemAt(Win32.Point point)
    {
        string? name = DesktopHit(point.ToLayout()).Name;
        return name is not null && _desktopMove?.Names.Contains(name, DesktopNames) != true ? name : null;
    }

    public void DesktopExternalDrop(Win32.Point point, string[] names)
    {
        RememberDesktopPlacement(point, names);
        if (!_closeRequested) Win32.SetTimer(Handle, DesktopChangeTimer, 150, 0);
    }

    public bool CanAcceptGroupFiles(string[] names) =>
        _takeoverRead is { } read && names.All(read.Items.ContainsKey);

    public bool AcceptDesktopDrop(nint data, Win32.Point point) => AcceptGroupDrop(data, null, point);

    public bool AcceptGroupDrop(nint data, GroupWindow? group, Win32.Point point)
    {
        if (DesktopDropEffect(data, 7) is not > 0 || _desktopMove is not { } move ||
            _takeoverRead is not { } read || move.Names.Any(name => !read.Items.ContainsKey(name))) return false;
        _desktopDrop = new(group?.Group.Id, group?.MemberAt(point), point);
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
        }
        else
        {
            foreach (var group in next.Groups) group.Members.RemoveAll(moving.Contains);
            StoreLooseDrop(next, names, anchor, drop.Point, grab, icon);
        }
        Commit(next);
        await RefreshItems();
    }
}
