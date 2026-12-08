using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class DockWindow
{
    private readonly List<FanEntry> _fan = [];
    private DockTile? _folder, _fanAnchor;
    private FanEntry? _pressedFan;
    private long _fanOpenedAt;
    private int _activation;
    private bool _folderLoaded;
    private string? _pendingPath;

    private sealed class FanEntry(string path, string title, DesktopItemVisual? icon) : IDisposable
    {
        public string Path { get; } = path;
        public string Title { get; } = title;
        public DesktopItemVisual? Icon { get; } = icon;
        public DockSpring Progress { get; } = new();
        public Win32.Rect Bounds { get; set; }
        public void Dispose() => Icon?.Dispose();
    }

    private async Task Activate(DockTile tile)
    {
        if (_folder == tile)
        {
            CloseFolder();
            return;
        }
        CloseFolder();
        int request = ++_activation;
        try
        {
            var item = tile.Item;
            if (item.Kind is DockItemKind.Documents or DockItemKind.Pictures or DockItemKind.ShellItem &&
                DockAssets.GetTarget(item) is { Length: > 0 } path)
            {
                _pendingPath = path;
                bool folder = await _assets.IsFolder(path);
                if (_disposed || request != _activation || !_tiles.Contains(tile)) return;
                _pendingPath = null;
                if (folder)
                {
                    await OpenFolder(tile, path, request);
                    return;
                }
            }
            await Launch(item, tile);
        }
        catch (Exception error) { if (!_disposed && request == _activation) _report("无法展开 Dock 文件夹。", error); }
    }

    private async Task OpenFolder(DockTile tile, string path, int request)
    {
        _folder = tile;
        _label = null;
        Win32.KillTimer(Handle, LabelTimer);
        if (_fanAnchor != tile || _fan.Count == 0)
        {
            DisposeFolderTiles();
            _fanAnchor = tile;
            _fanOpenedAt = Environment.TickCount64;
            _fan.Add(new FanEntry(path, "在资源管理器中打开", null));
        }
        Wake();
        if (_folderLoaded) return;

        var items = await _assets.Preview(path);
        if (_disposed || request != _activation || _folder != tile)
        {
            foreach (var (_, visual) in items) visual.Dispose();
            return;
        }
        foreach (var (child, visual) in items)
            _fan.Add(new FanEntry(child, visual.DisplayName, visual));
        _folderLoaded = true;
        Wake();
    }

    private void CloseFolder()
    {
        if (_folder is null && _pendingPath is null) return;
        _activation++;
        _pendingPath = null;
        _folder = null;
        _pressedFan = null;
        _hideAt = Environment.TickCount64 + 620;
        Wake();
    }

    private bool LayoutFan(double elapsed)
    {
        if (_fanAnchor is not { } anchor || _fan.Count == 0) return false;
        double x = anchor.Center.Value;
        double y = anchor.Bounds.Top + anchor.Bounds.Height * 0.45;
        int width = Math.Max(1, Math.Min(Scale(198), _width - Scale(24)));
        int height = Scale(34);
        int stride = Math.Min(Scale(39), Math.Max(1, ((int)y - Scale(64)) / Math.Max(1, _fan.Count - 1)));
        bool active = false;
        for (int i = 0; i < _fan.Count; i++)
        {
            var entry = _fan[i];
            bool waiting = _folder is not null && _animate && Environment.TickCount64 < _fanOpenedAt + i * 14;
            active |= waiting | Animate(entry.Progress, _folder is not null && !waiting ? 1 : 0, elapsed, 26);
            double progress = Math.Clamp(entry.Progress.Value, 0, 1);
            double direction = x >= _width / 2d ? -1 : 1;
            double curve = Scale(4 * i + 0.72 * i * i) * direction;
            double center = x + curve * progress;
            int cardWidth = Math.Max(1, (int)Math.Round(Scale(50) + (width - Scale(50)) * progress));
            int cardHeight = Math.Max(1, (int)Math.Round(Scale(14) + (height - Scale(14)) * progress));
            int left = Math.Clamp((int)Math.Round(center - cardWidth / 2d), 0, Math.Max(0, _width - cardWidth));
            int top = (int)Math.Round(y - (Scale(55) + i * stride) * progress - cardHeight / 2d);
            entry.Bounds = new(left, top, cardWidth, cardHeight);
        }
        if (_folder is null && !active)
        {
            DisposeFolderTiles();
            return true; // Shrink the overlay once all folder cards have left the screen.
        }
        return active;
    }

    private void DrawFan()
    {
        foreach (var entry in _fan)
        {
            if (entry.Progress.Value < 0.09) continue;
            var box = entry.Bounds;
            _canvas.RoundRect(new(box.Left - 1, box.Top + 2, box.Width + 2, box.Height + 2), Scale(10), 0x45000000);
            _canvas.RoundRect(box, Scale(10), CardColor);
            int pad = Scale(8);
            int image = Math.Min(Scale(25), box.Height - Scale(5));
            if (entry.Icon is not null && image > 0 && box.Width > image + pad * 3)
            {
                _canvas.Icon(entry.Icon, new(box.Left + pad, box.Top + (box.Height - image) / 2, image, image));
                box = new(box.Left + image + pad * 2, box.Top, box.Width - image - pad * 3, box.Height);
            }
            if (entry.Progress.Value > 0.65) _canvas.Text(entry.Title, box, Scale(12), TextColor);
        }
    }

    private FanEntry? HitFan(Win32.Point local) => _folder is null ? null :
        _fan.FindLast(entry => entry.Progress.Value > 0.55 && Contains(entry.Bounds, local.X, local.Y));

    private void DisposeFolderTiles()
    {
        foreach (var entry in _fan) entry.Dispose();
        _fan.Clear();
        _fanAnchor = null;
        _folderLoaded = false;
    }
}
