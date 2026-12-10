using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    private static readonly StringComparer DesktopNames = StringComparer.OrdinalIgnoreCase;
    private readonly List<DesktopIconLayer> _desktopLayers = [];
    private readonly DesktopSelection _desktopSelection = new();
    private readonly Dictionary<int, GroupItemCatalog> _looseCatalogs = [];
    private DesktopViewMetrics _nativeDesktopMetrics = new(48, 75, 98);
    private sealed record PendingPlacement(Win32.Point Point, HashSet<string>? Names, long Expires);
    private PendingPlacement? _pendingDesktopPlacement;
    private string? _renameNewItem;

    private void RememberDesktopPlacement(Win32.Point point, IEnumerable<string>? names)
    {
        var expected = names?.Select(Path.GetFileName).OfType<string>().ToHashSet(DesktopNames);
        if (expected is { Count: 0 }) return;
        _pendingDesktopPlacement = new(point, expected, Environment.TickCount64 + (names is null ? 3000 : 60_000));
    }

    private void SwitchDesktopMode(bool full, bool persist = true)
    {
        if (_fullDesktop == full) return;
        RunOperation(async () =>
        {
            bool previous = _fullDesktop;
            try
            {
                await StopTakeover();
                _fullDesktop = full;
                _takeoverRequested = true;
                await RefreshTakeover();
                if (!_takeoverActive) throw new InvalidOperationException("桌面模式未完成切换。");
                if (persist) SaveDesktopMode(full);
                SetStatus(full ? "已接管桌面图标。" : "已切换为仅管理分组。");
            }
            catch
            {
                await StopTakeover();
                _fullDesktop = persist ? previous : full;
                _takeoverRequested = !ReadOnly && _store.Notice is null;
                _resetShell = true;
                _nextShellConnect = 0;
                throw;
            }
        });
    }

    private void SaveDesktopMode(bool full)
    {
        string path = Path.Combine(AppContext.BaseDirectory, AppSettingsStore.FileName);
        _settings = AppSettingsStore.Update(path, current => current.WithDesktopTakeover(full));
        _settingsWriteTime = File.GetLastWriteTimeUtc(path);
    }

    public GroupItemGrid.Metrics GetLooseIconMetrics(uint dpi)
    {
        var font = GetItemGridMetrics(dpi).Font;
        int iconSize = _layout.LooseIconSizeDip ?? _nativeDesktopMetrics.IconSizeDip;
        int delta = iconSize - _nativeDesktopMetrics.IconSizeDip;
        return new(LooseIconGrid.Measure(iconSize, _nativeDesktopMetrics.SpacingXDip + delta,
            _nativeDesktopMetrics.SpacingYDip + delta, dpi, font.LineHeight), font);
    }

    public DesktopItemVisual? FindLooseVisual(string name, int iconPixels) =>
        _looseCatalogs.GetValueOrDefault(iconPixels)?.Find(name) ??
        _looseCatalogs.Values.Select(catalog => catalog.Find(name)).FirstOrDefault(visual => visual is not null) ??
        FindVisual(name);

    private string LooseDisplayName(DesktopIconCell cell)
    {
        int size = GetLooseIconMetrics(DesktopMonitorAt(cell.Bounds.Center).Dpi).Geometry.IconSize;
        return FindLooseVisual(cell.Name, size)?.DisplayName ?? cell.Name;
    }

    private async Task RefreshLooseVisuals(Dictionary<LayoutMonitor, List<DesktopIconCell>> cells, bool reload)
    {
        var needed = cells.GroupBy(
            entry => GetLooseIconMetrics(entry.Key.Dpi).Geometry.IconSize).ToArray();
        foreach (int size in _looseCatalogs.Keys.Except(needed.Select(group => group.Key)).ToArray())
        {
            _looseCatalogs[size].Dispose();
            _looseCatalogs.Remove(size);
        }
        foreach (var group in needed)
        {
            if (!_looseCatalogs.TryGetValue(group.Key, out var catalog))
                _looseCatalogs.Add(group.Key, catalog = new GroupItemCatalog(_shell));
            await catalog.RefreshAtPixelSize(group.SelectMany(entry => entry.Value.Select(cell => cell.Name)), reload, group.Key);
        }
    }

    private LayoutMonitor DesktopMonitorFor(string? id) =>
        _monitors.FirstOrDefault(m => DesktopNames.Equals(m.Id, id)) ?? _monitors.FirstOrDefault(m => m.Primary) ?? _monitors[0];

    private LayoutMonitor DesktopMonitorAt(GridPoint point) =>
        _monitors.FirstOrDefault(m => m.WorkArea.Contains(point)) ??
        (DesktopCoordinates.GetMonitorAtPoint(point.ToWin32()) is { } monitor ? DesktopMonitorFor(monitor.Id) : DesktopMonitorFor(null));

    private LayoutRect PreferredCell(DesktopIconPlacement place, LayoutMonitor monitor)
    {
        var metrics = GetLooseIconMetrics(monitor.Dpi).Geometry;
        return new(monitor.WorkArea.Left + LayoutScale.ToPixels(place.X, monitor.Dpi),
            monitor.WorkArea.Top + LayoutScale.ToPixels(place.Y, monitor.Dpi),
            Math.Min(metrics.CellWidth, monitor.WorkArea.Width), Math.Min(metrics.CellHeight, monitor.WorkArea.Height));
    }

    private LayoutRect NativeCell(TakeoverDesktopItem item, LayoutMonitor monitor)
    {
        var cell = PreferredCell(new(item.Name, monitor.Id, 0, 0, item.Identity), monitor);
        if (item.Position is not { } topLeft) return cell;
        var metrics = GetLooseIconMetrics(monitor.Dpi).Geometry;
        return FitCell(new(topLeft.X - (metrics.CellWidth - metrics.IconSize) / 2,
            topLeft.Y - LayoutScale.ToPixels(2, monitor.Dpi), cell.Width, cell.Height), monitor.WorkArea);
    }

    private static LayoutRect FitCell(LayoutRect cell, LayoutRect area) =>
        new(Math.Clamp(cell.Left, area.Left, area.Right - cell.Width),
            Math.Clamp(cell.Top, area.Top, area.Bottom - cell.Height), cell.Width, cell.Height);

    private static DesktopIconPlacement Placement(TakeoverDesktopItem item, LayoutMonitor monitor, LayoutRect cell) =>
        new(item.Name, monitor.Id, (cell.Left - monitor.WorkArea.Left) * 96d / monitor.Dpi,
            (cell.Top - monitor.WorkArea.Top) * 96d / monitor.Dpi, item.Identity);

    private bool ImportLooseIcons(DesktopLayout next, TakeoverRead read)
    {
        var stored = next.DesktopIcons.ToDictionary(icon => icon.ParsingName, DesktopNames);
        var uniqueIds = read.Items.Values.Where(item => item.Identity.HasValue).GroupBy(item => item.Identity!.Value)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single());
        bool importPositions = !next.LooseIconPositionsImported;
        bool changed = importPositions;
        next.LooseIconPositionsImported = true;
        foreach (var old in next.DesktopIcons.ToArray())
        {
            if (read.Items.ContainsKey(old.ParsingName) || old.Identity is not { } identity ||
                !uniqueIds.TryGetValue(identity, out var item) || stored.ContainsKey(item.Name) ||
                next.Groups.Any(group => group.Members.Contains(item.Name, DesktopNames)))
                continue;

            var renamed = old with { ParsingName = item.Name };
            next.DesktopIcons[next.DesktopIcons.IndexOf(old)] = renamed;
            stored.Remove(old.ParsingName);
            stored.Add(item.Name, renamed);
            _desktopSelection.Rename(old.ParsingName, item.Name);
            foreach (var group in next.Groups)
                for (int index = 0; index < group.Members.Count; index++)
                    if (DesktopNames.Equals(group.Members[index], old.ParsingName) && !group.IsMovedItem(old.ParsingName))
                        group.Members[index] = item.Name;
            changed = true;
        }

        var newNames = new HashSet<string>(DesktopNames);
        bool oneNewFile = _pendingDesktopPlacement is { Names: null } &&
            read.Items.Values.Count(item => Path.IsPathFullyQualified(item.Name) && !stored.ContainsKey(item.Name)) == 1;
        foreach (var item in read.Items.Values)
        {
            if (!importPositions && stored.TryGetValue(item.Name, out var old) && DesktopTakeoverLayout.SameIdentity(old, item.Identity))
            {
                if (old.Identity is null && item.Identity is not null)
                {
                    DesktopTakeoverLayout.Put(next, old with { Identity = item.Identity });
                    changed = true;
                }
                continue;
            }

            GridPoint? drop = null;
            if (!importPositions && !stored.ContainsKey(item.Name) && Path.IsPathFullyQualified(item.Name) &&
                _pendingDesktopPlacement is { } pending && pending.Expires >= Environment.TickCount64 &&
                (pending.Names is null || pending.Names.Remove(Path.GetFileName(item.Name))))
            {
                drop = pending.Point.ToLayout();
                if (pending.Names is null or { Count: 0 }) _pendingDesktopPlacement = null;
                if (pending.Names is null && oneNewFile &&
                    !item.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) &&
                    !item.Name.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                    _renameNewItem = item.Name;
            }
            var monitor = (drop ?? item.Position) is { } point ? DesktopMonitorAt(point) : DesktopMonitorFor(null);
            DesktopTakeoverLayout.Put(next, Placement(item, monitor, NativeCell(item with
            {
                Position = drop ?? item.Position,
            }, monitor)));
            newNames.Add(item.Name);
            changed = true;
        }
        if (newNames.Count == 0) return changed;

        foreach (var (monitor, cells) in BuildDesktopCells(next, read))
            foreach (var cell in cells)
                if (newNames.Contains(cell.Name))
                    DesktopTakeoverLayout.Put(next, Placement(read.Items[cell.Name], monitor, cell.Bounds));
        return true;
    }

    private Dictionary<LayoutMonitor, List<DesktopIconCell>> BuildDesktopCells(DesktopLayout layout, TakeoverRead read)
    {
        var lists = _monitors.ToDictionary(m => m, _ => new List<DesktopIconCell>());
        var occupied = _monitors.ToDictionary(m => m, _ => GroupObstacles());
        var grouped = layout.Groups.SelectMany(DesktopTakeoverLayout.ReferenceMembers).ToHashSet(DesktopNames);
        foreach (var placement in layout.DesktopIcons)
        {
            if (grouped.Contains(placement.ParsingName) || !read.Items.TryGetValue(placement.ParsingName, out var item) ||
                !DesktopTakeoverLayout.SameIdentity(placement, item.Identity)) continue;

            var monitor = DesktopMonitorFor(placement.MonitorId);
            var preferred = PreferredCell(placement, monitor);
            var free = LooseIconGrid.FindSpace(monitor.WorkArea, preferred, occupied[monitor], layout.AlignLooseIcons);
            if (free is null)
                foreach (var other in _monitors.Where(m => m != monitor))
                {
                    free = LooseIconGrid.FindSpace(other.WorkArea, PreferredCell(placement, other), occupied[other], layout.AlignLooseIcons);
                    if (free is null) continue;
                    monitor = other;
                    break;
                }

            var cell = free ?? FitCell(preferred, monitor.WorkArea);
            occupied[monitor].Add(cell);
            lists[monitor].Add(new(item.Name, cell));
        }
        return lists;
    }

    private List<LayoutRect> GroupObstacles() => _groups.Select(group => group.Bounds.ToLayout()).ToList();

    private bool RenderDesktopLayers(Dictionary<LayoutMonitor, List<DesktopIconCell>>? cells = null)
    {
        if (!_fullDesktop || _takeoverRead is not { } read) return true;
        if (_looseIconsSuppressed)
        {
            ClearDesktopLayers();
            return true;
        }
        for (int index = _desktopLayers.Count - 1; index >= 0; index--)
            if (!_monitors.Contains(_desktopLayers[index].Monitor))
            {
                _desktopLayers[index].Dispose();
                _desktopLayers.RemoveAt(index);
            }

        foreach (var monitor in _monitors)
            if (!_desktopLayers.Any(layer => layer.Monitor == monitor))
                _desktopLayers.Add(new DesktopIconLayer(this, monitor));

        cells ??= BuildDesktopCells(_layout, read);
        _desktopSelection.SetCells(cells.Values.SelectMany(list => list));
        return RedrawDesktop();
    }

    private bool RedrawDesktop()
    {
        bool drawn = true;
        foreach (var layer in _desktopLayers)
            drawn &= RedrawDesktopLayer(layer);
        return drawn;
    }

    private bool RedrawDesktopLayer(DesktopIconLayer layer) =>
        layer.Draw(_desktopSelection.Cells.Where(cell => DesktopMonitorAt(cell.Bounds.Center) == layer.Monitor).ToArray(),
            _desktopSelection, _desktopMarquee);

    private void ClearDesktopLayers()
    {
        CancelDesktopGesture();
        foreach (var layer in _desktopLayers) layer.Dispose();
        _desktopLayers.Clear();
        foreach (var catalog in _looseCatalogs.Values) catalog.Dispose();
        _looseCatalogs.Clear();
        _desktopSelection.Clear();
        _desktopSelection.SetCells([]);
    }

    private void StoreLooseDrop(DesktopLayout next, IReadOnlyList<string> names, string anchor, Win32.Point end, GridPoint grab)
    {
        if (_takeoverRead is not { } read) return;
        var moving = names.ToHashSet(DesktopNames);
        var prior = _desktopSelection.Cells.ToDictionary(cell => cell.Name, DesktopNames);
        var occupied = _monitors.ToDictionary(m => m, m => GroupObstacles().Concat(_desktopSelection.Cells
            .Where(cell => !moving.Contains(cell.Name) && m.WorkArea.Contains(cell.Bounds.Center)).Select(cell => cell.Bounds)).ToList());
        var anchorCell = prior.GetValueOrDefault(anchor).Bounds;
        var monitor = DesktopMonitorAt(end.ToLayout());
        double ratio = anchorCell.Width == 0 ? 1 : (double)monitor.Dpi / DesktopMonitorAt(anchorCell.Center).Dpi;
        var placements = new List<DesktopIconPlacement>(names.Count);
        foreach (string name in names.OrderByDescending(name => DesktopNames.Equals(anchor, name)))
        {
            var item = read.Items[name];
            var template = PreferredCell(new(name, monitor.Id, 0, 0, item.Identity), monitor);
            var old = prior.GetValueOrDefault(name).Bounds;
            int x = end.X + (old.Width == 0 ? -template.Width / 2 : (int)Math.Round((old.Left - anchorCell.Left - grab.X) * ratio));
            int y = end.Y + (old.Height == 0 ? -template.Height / 3 : (int)Math.Round((old.Top - anchorCell.Top - grab.Y) * ratio));
            var bounds = LooseIconGrid.FindSpace(monitor.WorkArea, new(x, y, template.Width, template.Height),
                occupied[monitor], next.AlignLooseIcons);
            if (bounds is not { } free) throw new InvalidOperationException("目标显示器没有足够的空格，布局已保留。");

            occupied[monitor].Add(free);
            placements.Add(Placement(item, monitor, free));
        }
        foreach (var placement in placements) DesktopTakeoverLayout.Put(next, placement);
    }

    private void ArrangeDesktop<T>(Func<DesktopIconCell, T> key, IComparer<T>? comparer = null)
    {
        var next = LayoutStore.Copy(_layout);
        if (_takeoverRead is not { } read) return;
        foreach (var monitor in _monitors)
        {
            var cells = _desktopSelection.Cells.Where(cell => monitor.WorkArea.Contains(cell.Bounds.Center)).ToArray();
            if (cells.Length == 0) continue;
            var sorted = cells.OrderBy(key, comparer).ThenBy(LooseDisplayName, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var area = monitor.WorkArea;
            var dimensions = cells[0].Bounds;
            var occupied = GroupObstacles();
            var slots = new List<LayoutRect>(sorted.Length);
            for (int x = area.Left; x <= area.Right - dimensions.Width && slots.Count < sorted.Length; x += dimensions.Width)
                for (int y = area.Top; y <= area.Bottom - dimensions.Height && slots.Count < sorted.Length; y += dimensions.Height)
                {
                    var candidate = new LayoutRect(x, y, dimensions.Width, dimensions.Height);
                    if (!occupied.Any(candidate.Overlaps)) slots.Add(candidate);
                }
            if (slots.Count != sorted.Length) continue;
            for (int i = 0; i < sorted.Length; i++)
                DesktopTakeoverLayout.Put(next, Placement(read.Items[sorted[i].Name], monitor, slots[i]));
        }
        Commit(next);
    }

    private void AlignDesktop()
    {
        if (_takeoverRead is not { } read) return;
        var next = LayoutStore.Copy(_layout);
        next.AlignLooseIcons = !next.AlignLooseIcons;
        if (next.AlignLooseIcons)
            foreach (var (monitor, cells) in BuildDesktopCells(next, read))
                foreach (var cell in cells)
                    DesktopTakeoverLayout.Put(next, Placement(read.Items[cell.Name], monitor, cell.Bounds));
        Commit(next);
    }
}
