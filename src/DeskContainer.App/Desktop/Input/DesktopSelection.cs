using DeskContainer.Core;

namespace DeskContainer.App;

internal readonly record struct DesktopIconCell(string Name, LayoutRect Bounds);

internal sealed class DesktopSelection
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private readonly HashSet<string> _selected = new(Names);
    private DesktopIconCell[] _order = [];

    public IReadOnlyList<DesktopIconCell> Cells => _order;
    public string[] Selected => _order.Where(cell => _selected.Contains(cell.Name)).Select(cell => cell.Name).ToArray();
    public bool HasSelection => _selected.Count != 0;
    public string? Focus { get; private set; }
    public string? Anchor { get; private set; }

    public void SetCells(IEnumerable<DesktopIconCell> cells)
    {
        var columns = new List<List<DesktopIconCell>>();
        int columnLeft = 0;
        foreach (var cell in cells.OrderBy(cell => cell.Bounds.Left))
        {
            if (columns.Count == 0 || cell.Bounds.Left - columnLeft >= Math.Max(1, cell.Bounds.Width / 2))
            {
                columns.Add([]);
                columnLeft = cell.Bounds.Left;
            }
            columns[^1].Add(cell);
        }
        _order = columns.SelectMany(column => column.OrderBy(cell => cell.Bounds.Top)).ToArray();
        var visible = _order.Select(cell => cell.Name).ToHashSet(Names);
        _selected.IntersectWith(visible);
        if (Focus is not null && !visible.Contains(Focus)) Focus = Selected.FirstOrDefault();
        if (Anchor is not null && !visible.Contains(Anchor)) Anchor = null;
    }

    public void Rename(string oldName, string newName)
    {
        if (_selected.Remove(oldName)) _selected.Add(newName);
        if (Names.Equals(Focus, oldName)) Focus = newName;
        if (Names.Equals(Anchor, oldName)) Anchor = newName;
    }

    public bool Contains(string name) => _selected.Contains(name);

    public void Clear()
    {
        _selected.Clear();
        Focus = Anchor = null;
    }

    public void All()
    {
        _selected.UnionWith(_order.Select(cell => cell.Name));
        Focus ??= _order.FirstOrDefault().Name;
        Anchor ??= Focus;
    }

    public void Point(string name, bool control, bool shift)
    {
        string? previousFocus = Focus;
        Focus = name;
        if (shift)
        {
            Anchor ??= previousFocus ?? name;
            int start = Array.FindIndex(_order, cell => Names.Equals(cell.Name, Anchor));
            int end = Array.FindIndex(_order, cell => Names.Equals(cell.Name, name));
            if (start < 0 || end < 0) return;
            if (!control) _selected.Clear();
            for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++)
                _selected.Add(_order[i].Name);
            return;
        }

        Anchor = name;
        if (!control) _selected.Clear();
        if (!control || !_selected.Remove(name)) _selected.Add(name);
    }

    public void ContextTarget(string name)
    {
        if (!Contains(name)) Point(name, false, false);
        else Focus = name;
    }

    public void ToggleFocus()
    {
        if (Focus is { } name) Point(name, control: true, shift: false);
    }

    public void Restore(IEnumerable<string> names, string? focus, string? anchor)
    {
        _selected.Clear();
        _selected.UnionWith(names);
        Focus = focus;
        Anchor = anchor;
    }

    public bool Marquee(LayoutRect bounds, IReadOnlySet<string> baseline, bool toggle)
    {
        bool changed = false;
        string? first = null, focused = null;
        foreach (var cell in _order)
        {
            bool hit = bounds.Overlaps(cell.Bounds);
            bool original = baseline.Count != 0 && baseline.Contains(cell.Name);
            if (hit ? !toggle || !original : original)
            {
                changed |= _selected.Add(cell.Name);
                first ??= cell.Name;
                if (hit) focused = cell.Name;
            }
            else changed |= _selected.Remove(cell.Name);
        }
        focused ??= first;
        changed |= !Names.Equals(Focus, focused);
        Anchor = Focus = focused;
        return changed;
    }

    public void Navigate(int x, int y, bool control, bool shift)
    {
        if (_order.Length == 0) return;
        var origin = _order.FirstOrDefault(cell => Names.Equals(cell.Name, Focus));
        if (origin.Name is null)
        {
            Point(_order[0].Name, false, shift);
            return;
        }

        string? next = null;
        long best = long.MaxValue;
        foreach (var cell in _order)
        {
            long dx = cell.Bounds.Center.X - origin.Bounds.Center.X;
            long dy = cell.Bounds.Center.Y - origin.Bounds.Center.Y;
            long forward = x * dx + y * dy;
            if (forward <= 0) continue;
            long sideways = y * dx + x * dy;
            long score = forward * forward + 4 * sideways * sideways;
            if (score >= best) continue;
            best = score;
            next = cell.Name;
        }
        if (next is null) return;
        if (control && !shift) Focus = next;
        else Point(next, control, shift);
    }

    public void NavigateToEdge(bool last, bool control, bool shift)
    {
        if (_order.Length == 0) return;
        string name = (last ? _order[^1] : _order[0]).Name;
        if (control && !shift) Focus = name;
        else Point(name, control, shift);
    }

    public bool SelectByPrefix(string prefix, Func<DesktopIconCell, string> displayName, bool cycle)
    {
        int current = Array.FindIndex(_order, cell => Names.Equals(cell.Name, Focus));
        int start = Math.Max(0, current + (cycle ? 1 : 0));
        for (int index = 0; index < _order.Length; index++)
        {
            var cell = _order[(start + index) % _order.Length];
            if (!displayName(cell).StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase)) continue;
            Point(cell.Name, control: false, shift: false);
            return true;
        }
        return false;
    }
}
