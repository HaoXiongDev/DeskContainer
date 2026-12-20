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
    private sealed record PendingPlacement(Win32.Point Point, HashSet<string>? Names, long Expires, bool RenameNewItem);
    private PendingPlacement? _pendingDesktopPlacement;
    private string? _renameNewItem;

    private void RememberDesktopPlacement(Win32.Point point, IEnumerable<string>? names, bool renameNewItem = true)
    {
        var expected = names?.Select(Path.GetFileName).OfType<string>().ToHashSet(DesktopNames);
        if (expected is { Count: 0 }) return;
        _pendingDesktopPlacement = new(point, expected, Environment.TickCount64 + (names is null ? 3000 : 60_000), renameNewItem);
    }

    public GroupItemGrid.Metrics GetLooseIconMetrics(uint dpi)
    {
        var font = GetItemFont(dpi);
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
            await catalog.RefreshAtPixelSize(group.SelectMany(entry => entry.Value.Select(cell => cell.Name)), reload, group.Key,
                showShortcutArrow: false, style: _appearance.IconStyle);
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

    private int DesktopGridOriginY(LayoutMonitor monitor, IReadOnlyList<LayoutRect>? itemBounds = null)
    {
        var bounds = itemBounds ?? _takeoverRead?.ItemBounds;
        if (bounds is not { Count: > 0 }) return 0;
        var font = GetItemFont(monitor.Dpi);
        var native = LooseIconGrid.Measure(_nativeDesktopMetrics.IconSizeDip,
            _nativeDesktopMetrics.SpacingXDip, _nativeDesktopMetrics.SpacingYDip, monitor.Dpi, font.LineHeight);
        return LooseIconGrid.MeasureOriginY(monitor.WorkArea, native.CellHeight, bounds);
    }

    private LayoutRect NativeCell(TakeoverDesktopItem item, LayoutMonitor monitor, IReadOnlyList<LayoutRect>? itemBounds = null)
    {
        var cell = PreferredCell(new(item.Name, monitor.Id, 0, 0, item.Identity), monitor);
        if (item.Position is not { } topLeft) return cell;
        var metrics = GetLooseIconMetrics(monitor.Dpi).Geometry;
        int cellLeft = topLeft.X - (metrics.CellWidth - metrics.IconSize) / 2;
        int cellTop = topLeft.Y - GroupItemGrid.IconLayoutStyle.Desktop.TopOffset;
        if (itemBounds is { Count: > 0 })
        {
            foreach (var rect in itemBounds)
            {
                if (rect.Width > 0 && rect.Width <= metrics.CellWidth * 2 &&
                    Math.Abs(rect.Left - cellLeft) <= 2 &&
                    Math.Abs(rect.Top - cellTop) <= metrics.CellHeight / 2)
                {
                    cellTop = rect.Top;
                    break;
                }
            }
        }
        return FitCell(new(cellLeft, cellTop, cell.Width, cell.Height), monitor.WorkArea);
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
        bool configureGrid = !next.AlignLooseIconsConfigured;
        bool changed = importPositions || configureGrid || !next.LooseIconGridStateImported;
        next.LooseIconPositionsImported = true;
        next.LooseIconGridStateImported = true;
        next.AlignLooseIconsConfigured = true;
        if (configureGrid)
        {
            next.AlignLooseIcons = true;
            if (read.NativeAutoArrange) next.AutoArrangeLooseIcons = true;
        }
        bool snappedExisting = configureGrid && (next.AlignLooseIcons || next.AutoArrangeLooseIcons);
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
        bool oneNewFile = _pendingDesktopPlacement is { Names: null, RenameNewItem: true } &&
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
            }, monitor, drop is null ? read.ItemBounds : null)));
            newNames.Add(item.Name);
            changed = true;
        }
        if (newNames.Count == 0 && !snappedExisting) return changed;

        foreach (var (monitor, cells) in BuildDesktopCells(next, read))
            foreach (var cell in cells)
                if (snappedExisting || newNames.Contains(cell.Name))
                    DesktopTakeoverLayout.Put(next, Placement(read.Items[cell.Name], monitor, cell.Bounds));
        return true;
    }

    private Dictionary<LayoutMonitor, List<DesktopIconCell>> BuildDesktopCells(DesktopLayout layout, TakeoverRead read)
    {
        var lists = _monitors.ToDictionary(m => m, _ => new List<DesktopIconCell>());
        var occupied = _monitors.ToDictionary(m => m, _ => new List<LayoutRect>());
        var footprints = _monitors.ToDictionary(m => m, GetLoosePlacement);
        var origins = _monitors.ToDictionary(m => m, m => DesktopGridOriginY(m, read.ItemBounds));
        bool freePlacement = !layout.AutoArrangeLooseIcons && !layout.AlignLooseIcons;
        var grouped = layout.Groups.SelectMany(DesktopTakeoverLayout.ReferenceMembers).ToHashSet(DesktopNames);
        foreach (var placement in layout.DesktopIcons)
        {
            if (grouped.Contains(placement.ParsingName) || !read.Items.TryGetValue(placement.ParsingName, out var item) ||
                !DesktopTakeoverLayout.SameIdentity(placement, item.Identity)) continue;

            var monitor = DesktopMonitorFor(placement.MonitorId);
            var preferred = PreferredCell(placement, monitor);
            var free = FindDesktopSlot(monitor, preferred);
            if (free is null)
                foreach (var other in _monitors.Where(m => m != monitor))
                {
                    free = FindDesktopSlot(other, PreferredCell(placement, other));
                    if (free is null) continue;
                    monitor = other;
                    break;
                }

            var cell = free ?? FitCell(preferred, monitor.WorkArea);
            occupied[monitor].Add(freePlacement ? footprints[monitor].OccupiedBounds(cell) : cell);
            lists[monitor].Add(new(item.Name, cell));
        }
        return lists;

        // Auto arrange compacts each screen in column order. Manual mode scales the saved DIP anchor.
        LayoutRect? FindDesktopSlot(LayoutMonitor monitor, LayoutRect preferred) => layout.AutoArrangeLooseIcons
            ? LooseIconGrid.FindFirstSlot(monitor.WorkArea, preferred.Width, preferred.Height, occupied[monitor], origins[monitor])
            : freePlacement ? footprints[monitor].FindSpace(monitor.WorkArea, preferred, occupied[monitor])
            : LooseIconGrid.FindSpace(monitor.WorkArea, preferred, occupied[monitor], align: true, origins[monitor]);
    }

    private LooseIconPlacement GetLoosePlacement(LayoutMonitor monitor)
    {
        var metrics = GetLooseIconMetrics(monitor.Dpi);
        return new(monitor.Dpi, metrics.Geometry.IconSize, metrics.Font.LineHeight);
    }

    private bool RenderDesktopLayers(Dictionary<LayoutMonitor, List<DesktopIconCell>>? cells = null)
    {
        if (_takeoverRead is not { } read) return true;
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
        // Keep the desktop surface available for background commands when loose icons are hidden.
        _desktopSelection.SetCells(_layout.HideLooseIcons ? [] : cells.Values.SelectMany(list => list));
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

    private void StoreLooseDrop(DesktopLayout next, IReadOnlyList<string> names, string anchor, Win32.Point end,
        GridPoint grab, DragIcon icon = default)
    {
        if (_takeoverRead is not { } read) return;
        var moving = names.ToHashSet(DesktopNames);
        var cells = _layout.HideLooseIcons ? BuildDesktopCells(_layout, read).Values.SelectMany(list => list) : _desktopSelection.Cells;
        var prior = cells.ToDictionary(cell => cell.Name, DesktopNames);
        var anchorCell = prior.GetValueOrDefault(anchor).Bounds;
        var monitor = DesktopMonitorAt(end.ToLayout());
        int originY = DesktopGridOriginY(monitor, read.ItemBounds);
        var footprint = GetLoosePlacement(monitor);
        bool freePlacement = !next.AutoArrangeLooseIcons && !next.AlignLooseIcons;
        var occupied = new List<LayoutRect>();
        foreach (var cell in prior.Values)
            if (!moving.Contains(cell.Name) && monitor.WorkArea.Contains(cell.Bounds.Center))
                occupied.Add(freePlacement ? footprint.OccupiedBounds(cell.Bounds) : cell.Bounds);
        double ratio = anchorCell.Width == 0 ? 1 : (double)monitor.Dpi / DesktopMonitorAt(anchorCell.Center).Dpi;
        var placements = new List<DesktopIconPlacement>(names.Count);
        LayoutRect? snappedAnchor = null;
        foreach (string name in names.OrderByDescending(name => DesktopNames.Equals(anchor, name)))
        {
            var item = read.Items[name];
            var template = PreferredCell(new(name, monitor.Id, 0, 0, item.Identity), monitor);
            var old = prior.GetValueOrDefault(name).Bounds;
            var targetGrab = old.Width == 0 ? GrabOnTargetDesktop(icon, template, monitor) : default;
            int x;
            int y;
            if (old.Width > 0 && snappedAnchor is { } anchored && !freePlacement && !next.AutoArrangeLooseIcons)
            {
                var origin = LooseIconGrid.AlignedDropOrigin(anchored, anchorCell, old, ratio);
                x = origin.X;
                y = origin.Y;
            }
            else
            {
                x = end.X + (old.Width == 0 ? -targetGrab.X : (int)Math.Round((old.Left - anchorCell.Left - grab.X) * ratio));
                y = end.Y + (old.Height == 0 ? -targetGrab.Y : (int)Math.Round((old.Top - anchorCell.Top - grab.Y) * ratio));
            }
            var preferred = new LayoutRect(x, y, template.Width, template.Height);
            var bounds = next.AutoArrangeLooseIcons
                ? LooseIconGrid.FindFirstSlot(monitor.WorkArea, template.Width, template.Height, occupied, originY)
                : freePlacement ? footprint.FindSpace(monitor.WorkArea, preferred, occupied)
                : LooseIconGrid.FindSpace(monitor.WorkArea, preferred, occupied, align: true, originY);
            if (bounds is not { } free) throw new InvalidOperationException("目标显示器没有足够的空格，布局已保留。");

            occupied.Add(freePlacement ? footprint.OccupiedBounds(free) : free);
            placements.Add(Placement(item, monitor, free));
            snappedAnchor ??= free;
        }
        if (next.AutoArrangeLooseIcons)
        {
            // Return group members to the end of the loose-icon order, where the new slots were reserved.
            next.DesktopIcons.RemoveAll(icon => moving.Contains(icon.ParsingName));
        }
        else if (freePlacement)
        {
            // A previously displaced neighbour must keep its on-screen bounds when the layout is rebuilt.
            foreach (var cell in prior.Values)
                if (!moving.Contains(cell.Name) && read.Items.TryGetValue(cell.Name, out var item))
                    DesktopTakeoverLayout.Put(next, Placement(item, DesktopMonitorAt(cell.Bounds.Center), cell.Bounds));
        }
        foreach (var placement in placements) DesktopTakeoverLayout.Put(next, placement);
    }

    private GridPoint GrabOnTargetDesktop(DragIcon source, LayoutRect template, LayoutMonitor monitor)
    {
        if (source.Bounds.Width <= 0) return new(template.Width / 2, template.Height / 3);
        int size = GetLooseIconMetrics(monitor.Dpi).Geometry.IconSize;
        var target = GroupItemGrid.IconBounds(new(0, 0, template.Width, template.Height),
            size, GroupItemGrid.IconLayoutStyle.Desktop.TopOffset);
        double ratio = (double)size / source.Bounds.Width;
        return new(target.Left + (int)Math.Round(-source.Offset.X * ratio),
            target.Top + (int)Math.Round(-source.Offset.Y * ratio));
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
            int startY = LooseIconGrid.GridStartY(area, dimensions.Height, DesktopGridOriginY(monitor, read.ItemBounds));
            var slots = new List<LayoutRect>(sorted.Length);
            for (int x = area.Left; x <= area.Right - dimensions.Width && slots.Count < sorted.Length; x += dimensions.Width)
                for (int y = startY; y <= area.Bottom - dimensions.Height && slots.Count < sorted.Length; y += dimensions.Height)
                    slots.Add(new LayoutRect(x, y, dimensions.Width, dimensions.Height));
            if (slots.Count != sorted.Length) continue;
            for (int i = 0; i < sorted.Length; i++)
                DesktopTakeoverLayout.Put(next, Placement(read.Items[sorted[i].Name], monitor, slots[i]));
        }
        if (next.AutoArrangeLooseIcons)
        {
            // Auto arrange uses the stored order, so preserve the result of the chosen sort there too.
            next.DesktopIcons = next.DesktopIcons.OrderBy(icon => icon.MonitorId)
                .ThenBy(icon => icon.X).ThenBy(icon => icon.Y).ToList();
        }
        Commit(next);
    }

    private void AlignDesktop()
    {
        if (_takeoverRead is not { } read) return;
        var next = LayoutStore.Copy(_layout);
        next.LooseIconGridStateImported = true;
        next.AlignLooseIconsConfigured = true;
        next.AlignLooseIcons = !next.AlignLooseIcons;
        if (next.AlignLooseIcons)
            foreach (var (monitor, cells) in BuildDesktopCells(next, read))
                foreach (var cell in cells)
                    DesktopTakeoverLayout.Put(next, Placement(read.Items[cell.Name], monitor, cell.Bounds));
        Commit(next);
    }

    private void ToggleDesktopAutoArrange()
    {
        if (_takeoverRead is not { } read) return;
        var next = LayoutStore.Copy(_layout);
        next.LooseIconGridStateImported = true;
        next.AlignLooseIconsConfigured = true;
        next.AutoArrangeLooseIcons = !next.AutoArrangeLooseIcons;
        // Use the current visual order when enabling and keep the compacted positions when disabling.
        foreach (var (monitor, cells) in BuildDesktopCells(_layout, read))
            foreach (var cell in cells)
                DesktopTakeoverLayout.Put(next, Placement(read.Items[cell.Name], monitor, cell.Bounds));
        if (next.AutoArrangeLooseIcons)
            next.DesktopIcons = next.DesktopIcons.OrderBy(icon => icon.MonitorId, DesktopNames)
                .ThenBy(icon => icon.X).ThenBy(icon => icon.Y).ToList();
        Commit(next);
    }

    private void ToggleLooseDesktopIcons()
    {
        var next = LayoutStore.Copy(_layout);
        next.HideLooseIcons = !next.HideLooseIcons;
        Commit(next);
        PlaceGroupsAboveDesktop();
    }
}
