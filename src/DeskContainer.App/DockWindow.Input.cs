using System.Diagnostics;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class DockWindow
{
    private PointerPress? _press;
    private DockDragVisual? _dragVisual;
    private DockTile[]? _orderBeforeDrag;
    private readonly DockSpring _dragX = new(), _dragY = new();
    private long _lastDragMove;

    private sealed record PointerPress(DockTile Tile, Win32.Point Start, Win32.Point GrabOffset);

    private void MovePointer()
    {
        if (Win32.GetCursorPos(out var screen) == 0) return;
        if (!_tracking)
        {
            _tracking = true;
            DockPlatform.TrackPointerExit(Handle);
        }
        var local = ToLocal(screen);
        if (_press is not null)
        {
            MovePress(screen);
            return;
        }
        _pointerOnDock = local.Y >= _plate.Top - Scale(40) && local.Y < _plate.Bottom &&
            local.X >= _plate.Left - Scale(6) && local.X < _plate.Right + Scale(6);
        _hoverX = _pointerOnDock ? local.X : double.NaN;
        SetHover(_pointerOnDock ? HitTile(local) : null);
        Wake();
    }

    private void SetHover(DockTile? tile)
    {
        if (_hover == tile) return;
        _hover = tile;
        _label = null;
        Win32.KillTimer(Handle, LabelTimer);
        if (tile is not null && _folder is null) Win32.SetTimer(Handle, LabelTimer, 320, 0);
    }

    private Win32.Point ToLocal(Win32.Point screen) => new(screen.X - _origin.X, screen.Y - _origin.Y);

    private DockTile? HitTile(Win32.Point point) =>
        _tiles.Where(tile => point.X >= tile.Bounds.Left - Scale(3) && point.X < tile.Bounds.Right + Scale(3) &&
            point.Y >= tile.Bounds.Top - Scale(3) && point.Y < tile.Bounds.Bottom + Scale(3))
            .MinBy(tile => Math.Abs(tile.Center.Value - point.X));

    private void BeginPress()
    {
        if (Win32.GetCursorPos(out var screen) == 0) return;
        var local = ToLocal(screen);
        if (HitFan(local) is { } fan)
        {
            _pressedFan = fan;
            Win32.SetCapture(Handle);
            return;
        }
        if (HitTile(local) is not { } tile)
        {
            CloseFolder();
            return;
        }
        if (_dragVisual is not null && _dragVisual.Tile != tile) CompleteDragVisual();
        int size = _dragVisual?.Size ?? tile.Bounds.Width;
        int left = _dragVisual is not null ? (int)Math.Round(_dragX.Value) : _origin.X + tile.Bounds.Left;
        int top = _dragVisual is not null ? (int)Math.Round(_dragY.Value) : _origin.Y + tile.Bounds.Top;
        _press = new(tile, screen, new(Math.Clamp(screen.X - left, 0, size), Math.Clamp(screen.Y - top, 0, size)));
        if (_dragVisual is not null) _orderBeforeDrag = _tiles.ToArray();
        _lastDragMove = 0;
        Win32.SetCapture(Handle);
        _label = null;
        Wake();
    }

    private void AdvancePress()
    {
        if (_press is null || Win32.GetCursorPos(out var point) == 0) return;
        if (Win32.GetAsyncKeyState(0x1b) < 0) FinishPress(commit: false);
        else if (Win32.GetAsyncKeyState(1) >= 0) ReleasePointer();
        else MovePress(point);
    }

    private void MovePress(Win32.Point screen)
    {
        if (_press is not { } press) return;
        int distance = Math.Max(Math.Abs(screen.X - press.Start.X), Math.Abs(screen.Y - press.Start.Y));
        if (_dragVisual is null && distance >= Scale(5))
        {
            CloseFolder();
            _orderBeforeDrag = _tiles.ToArray();
            var visual = _assets.Find(press.Tile.Item);
            _dragVisual = new DockDragVisual(press.Tile, visual, press.Tile.Bounds.Width, TextColor);
        }
        if (_dragVisual is null) return;

        int x = screen.X - press.GrabOffset.X;
        int y = screen.Y - press.GrabOffset.Y;
        if (_lastDragMove == 0 || x != _dragX.Value || y != _dragY.Value)
        {
            long now = Stopwatch.GetTimestamp();
            double elapsed = Stopwatch.GetElapsedTime(_lastDragMove, now).TotalSeconds;
            int limit = Scale(1500);
            double vx = elapsed is > 0 and < 0.085 ? Math.Clamp((x - _dragX.Value) / elapsed, -limit, limit) : 0;
            double vy = elapsed is > 0 and < 0.085 ? Math.Clamp((y - _dragY.Value) / elapsed, -limit, limit) : 0;
            _dragX.Reset(x, vx);
            _dragY.Reset(y, vy);
            _lastDragMove = now;
        }
        _dragVisual.Move(x, y);

        var local = ToLocal(screen);
        if (!IsOverRail(local)) return;
        int index = _tiles.IndexOf(press.Tile);
        if (index < 0) return;
        // Use the stable slot centers so a neighbor moving out of the way cannot reverse the insertion.
        double baseLeft = (_width - (_tiles.Count - 1) * _slot) / 2d;
        int wanted = Math.Clamp((int)Math.Round((x + _dragVisual.Size / 2d - _origin.X - baseLeft) / _slot),
            0, _tiles.Count - 1);
        if (wanted == index) return;
        _tiles.RemoveAt(index);
        _tiles.Insert(wanted, press.Tile);
    }

    private bool IsOverRail(Win32.Point point) =>
        point.X >= _plate.Left - Scale(12) && point.X <= _plate.Right + Scale(12) &&
        point.Y >= _plate.Top - Scale(48) && point.Y <= _plate.Bottom + Scale(8);

    private void ReleasePointer()
    {
        if (Win32.GetCursorPos(out var screen) == 0)
        {
            FinishPress(commit: false);
            return;
        }
        var local = ToLocal(screen);
        if (_pressedFan is { } fan)
        {
            _pressedFan = null;
            if (Win32.GetCapture() == Handle) Win32.ReleaseCapture();
            if (fan == HitFan(local))
            {
                CloseFolder();
                _ = Launch(new DockItem(DockItemKind.ShellItem, fan.Path), null);
            }
            return;
        }
        if (_press is not { } press) return;
        bool drag = _dragVisual is not null;
        FinishPress(commit: IsOverRail(local));
        if (!drag && (HitTile(local) == press.Tile ||
            Math.Max(Math.Abs(screen.X - press.Start.X), Math.Abs(screen.Y - press.Start.Y)) <= Scale(4)))
            _ = Activate(press.Tile);
        MovePointer();
    }

    private void FinishPress(bool commit)
    {
        _pressedFan = null;
        if (_press is null)
        {
            if (Win32.GetCapture() == Handle) Win32.ReleaseCapture();
            return;
        }
        _press = null;
        if (Stopwatch.GetElapsedTime(_lastDragMove).TotalMilliseconds > 75)
        {
            _dragX.Reset(_dragX.Value);
            _dragY.Reset(_dragY.Value);
        }
        if (Win32.GetCapture() == Handle) Win32.ReleaseCapture();
        if (_orderBeforeDrag is { } before)
        {
            _orderBeforeDrag = null;
            if (commit && !before.SequenceEqual(_tiles))
            {
                var requested = _tiles.Select(tile => tile.Item).ToArray();
                if (!ChangeItems(current => requested.Where(item => current.Any(old => SameItem(item, old)))
                    .Concat(current.Where(item => !requested.Any(old => SameItem(item, old)))))) RestoreOrder(before);
            }
            else if (!commit) RestoreOrder(before);
        }
        Wake();
    }

    private void RestoreOrder(DockTile[] order)
    {
        _tiles.Clear();
        _tiles.AddRange(order);
    }

    private bool PlaceDragVisual(double elapsed)
    {
        if (_dragVisual is not { } visual || _press is not null) return false;
        var tile = visual.Tile;
        if (!_tiles.Contains(tile))
        {
            CompleteDragVisual();
            return false;
        }
        double x = _origin.X + tile.Bounds.Left + (tile.Bounds.Width - visual.Size) / 2d;
        double y = _origin.Y + tile.Bounds.Top + (tile.Bounds.Height - visual.Size) / 2d;
        bool active = Animate(_dragX, x, elapsed, 27, 0.9) | Animate(_dragY, y, elapsed, 27, 0.9);
        visual.Move((int)Math.Round(_dragX.Value), (int)Math.Round(_dragY.Value));
        if (!active) CompleteDragVisual();
        return active;
    }

    private void CompleteDragVisual()
    {
        _dragVisual?.Dispose();
        _dragVisual = null;
    }

    private void Pin(string[] paths)
    {
        if (_disposed) return;
        ChangeItems(current => paths.Aggregate(current.ToList(), (items, path) =>
        {
            var item = new DockItem(DockItemKind.ShellItem, path);
            if (items.Count < DockSettings.MaximumItems && !string.IsNullOrWhiteSpace(path) &&
                !items.Any(old => SameItem(old, item))) items.Add(item);
            return items;
        }));
    }

    private bool ChangeItems(Func<IReadOnlyList<DockItem>, IEnumerable<DockItem>> change)
    {
        if (_disposed) return false;
        try
        {
            string file = Path.Combine(AppContext.BaseDirectory, AppSettingsStore.FileName);
            var result = AppSettingsStore.Update(file, current => new AppSettings
            {
                GroupSnap = current.GroupSnap,
                NewGroup = current.NewGroup,
                Appearance = current.Appearance,
                Groups = current.Groups,
                Dock = current.Dock with { Items = change(current.Dock.ResolveItems()).ToList() },
            });
            Apply(result.Dock);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _report("无法保存 Dock 图标。", error);
            return false;
        }
    }

    private void ShowContextMenu()
    {
        if (Win32.GetCursorPos(out var point) == 0) return;
        var tile = HitTile(ToLocal(point));
        nint menu = Win32.CreatePopupMenu();
        if (menu == 0) return;
        CloseFolder();
        _menuOpen = true;
        nint previous = Win32.GetForegroundWindow();
        uint action;
        try
        {
            if (tile is not null)
            {
                Win32.AppendMenu(menu, 0, 1, "打开");
                Win32.AppendMenu(menu, 0, 2, "从 Dock 移除");
                Win32.AppendMenu(menu, 0x0800, 0, null);
            }
            Win32.AppendMenu(menu, 0, 3, "DeskContainer 设置…");
            if (tile is null) Win32.AppendMenu(menu, 0, 4, "恢复默认图标");
            Win32.SetForegroundWindow(Handle);
            action = Win32.TrackPopupMenu(menu, 0x0102, point.X, point.Y, 0, Handle, 0);
        }
        finally
        {
            _menuOpen = false;
            Win32.PostMessage(Handle, 0, 0, 0);
            Win32.DestroyMenu(menu);
            if (previous != 0 && previous != Handle && Win32.GetForegroundWindow() == Handle)
                Win32.SetForegroundWindow(previous);
        }
        if (action == 1 && tile is not null) _ = Launch(tile.Item, tile);
        if (action == 2 && tile is not null) ChangeItems(items => items.Where(item => !SameItem(item, tile.Item)));
        if (action == 3) _openSettings();
        if (action == 4) ChangeItems(_ => new DockSettings().ResolveItems());
        _hideAt = Environment.TickCount64 + 620;
    }

    private async Task Launch(DockItem item, DockTile? tile)
    {
        try
        {
            await _assets.Invoke(item);
            if (tile is not null && !_disposed && _animate)
            {
                tile.Lift.Reset(tile.Lift.Value, Math.Max(Scale(930), tile.Lift.Velocity));
                Wake();
            }
        }
        catch (Exception error) { if (!_disposed) _report("无法打开 Dock 项目。", error); }
    }

    private sealed class DockDragVisual : IDisposable
    {
        private readonly NativeWindow _window;
        private int _x = int.MinValue, _y = int.MinValue;
        public DockTile Tile { get; }
        public int Size { get; }

        public DockDragVisual(DockTile tile, DesktopItemVisual? icon, int size, uint textColor)
        {
            Tile = tile;
            Size = Math.Max(1, size);
            const uint transparent = 0x20;
            _window = new NativeWindow("", Popup, NoActivateTool | Layered | transparent, default, 0,
                static (message, _, _) => message == 0x0084 ? -1 : null);
            using var canvas = new DockCanvas();
            try
            {
                canvas.Begin(Size, Size);
                var bounds = new Win32.Rect(0, 0, Size, Size);
                if (icon is not null) canvas.Icon(icon, bounds);
                else canvas.Text(DockAssets.GetName(tile.Item), bounds, 12, textColor);
                canvas.Present(_window.Handle, default);
            }
            catch
            {
                _window.Dispose();
                throw;
            }
        }

        public void Move(int x, int y)
        {
            if (_x == x && _y == y) return;
            Win32.SetWindowPos(_window.Handle, -1, x, y, 0, 0, 0x51);
            _x = x;
            _y = y;
        }

        public void Dispose() => _window.Dispose();
    }
}
