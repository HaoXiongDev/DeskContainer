namespace DeskContainer.Core;

// The reference monitor describes the work area when the user last positioned this window.
// Bounds are always derived from the saved DIPs, never from a previous adaptation.
public readonly record struct GroupPlacementInput(DesktopGroup Anchor, LayoutMonitor Reference, GridPoint Minimum);

public static class AdaptiveGroupLayout
{
    private sealed record Item(Guid Id, LayoutRect Source, GridPoint Minimum, int ExpandedHeight, bool Collapsed);

    public static Dictionary<Guid, LayoutRect> Arrange(IReadOnlyList<GroupPlacementInput> inputs,
        LayoutMonitor monitor, bool collapseEnabled, int gapDip) =>
        Arrange(inputs, monitor, collapseEnabled, gapDip, null);

    internal static Dictionary<Guid, LayoutRect> Arrange(IReadOnlyList<GroupPlacementInput> inputs,
        LayoutMonitor monitor, bool collapseEnabled, int gapDip, IReadOnlySet<Guid>? inherited)
    {
        var area = monitor.WorkArea;
        var result = new Dictionary<Guid, LayoutRect>();
        if (inputs.Count == 0) return result;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(area.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(area.Height);
        int header = Math.Min(area.Height, LayoutScale.ToPixels(GroupGridLayout.HeaderHeight, monitor.Dpi));
        int proximity = LayoutScale.ToPixels(Math.Max(16, gapDip + 2), monitor.Dpi);
        var occupied = new List<(Item Item, LayoutRect Bounds)>();
        bool needsWrap = false;
        int Pixels(double dip) => LayoutScale.ToPixels(dip, monitor.Dpi);

        // Keep the original title anchor for groups that expand upwards at the bottom edge.
        if (inherited is null && inputs.All(input => input.Reference == monitor &&
            Pixels(input.Anchor.X) + Math.Max(input.Minimum.X, Pixels(input.Anchor.Width)) <= area.Width &&
            Pixels(input.Anchor.Y) + (collapseEnabled ? header : Math.Max(input.Minimum.Y, Pixels(input.Anchor.Height))) <= area.Height))
            return inputs.ToDictionary(input => input.Anchor.Id, input =>
                GroupPlacement.RestoreBounds(input.Anchor, monitor, input.Minimum, collapseEnabled));

        foreach (var batch in inputs.GroupBy(input => (input.Reference, Inherited: inherited?.Contains(input.Anchor.Id))))
        {
            var reference = batch.Key.Reference;
            int width = (int)Math.Round(reference.WorkArea.Width * (double)monitor.Dpi / reference.Dpi);
            int height = (int)Math.Round(reference.WorkArea.Height * (double)monitor.Dpi / reference.Dpi);
            // The app may have been started on a smaller display than the saved layout.
            bool outsideReference = batch.Any(input => Pixels(input.Anchor.Y) + header > height ||
                Pixels(input.Anchor.X) + Pixels(input.Anchor.Width) > width);
            var items = batch.Select(input =>
            {
                var group = input.Anchor;
                bool collapsed = collapseEnabled && group.IsCollapsed;
                int fullHeight = Math.Max(input.Minimum.Y, Pixels(group.Height));
                var source = new LayoutRect(Pixels(group.X), Pixels(group.Y),
                    Math.Max(input.Minimum.X, Pixels(group.Width)), collapsed ? header : fullHeight);
                if (collapseEnabled && !collapsed && !outsideReference && source.Bottom > height)
                    source = new(source.Left, GroupCollapse.ExpandedTop(source, header, new(0, 0, width, height)),
                        source.Width, source.Height);
                return new Item(group.Id, source, new(Math.Clamp(input.Minimum.X, 1, area.Width),
                    collapsed ? header : Math.Clamp(input.Minimum.Y, 1, area.Height)), fullHeight, collapsed);
            }).ToArray();
            if (outsideReference)
            {
                height = Math.Max(area.Height, items.Max(item => item.Source.Bottom));
                width = Math.Max(area.Width, items.Max(item => item.Source.Right));
            }

            var clusters = Clusters(items, proximity).Select(Fit).ToList();
            // Independent chains may meet after translation. Refit the colliding chains together
            // so both can give up space. Each merge reduces the number of chains.
            for (int i = 0; i < clusters.Count; i++)
            {
                for (int j = 0; j < i; j++)
                {
                    if (!clusters[i].Values.Any(rect => clusters[j].Values.Any(rect.Overlaps))) continue;
                    clusters[j] = Fit([.. clusters[j].Keys, .. clusters[i].Keys]);
                    clusters.RemoveAt(i);
                    i = j - 1;
                    break;
                }
            }

            foreach (var cluster in clusters)
            {
                foreach (var (item, preferred) in cluster)
                {
                    // Fall back to free space when the minimum sizes cannot fit in the original order.
                    var obstacles = occupied.Where(other => !cluster.ContainsKey(other.Item) ||
                        !other.Item.Source.Overlaps(item.Source)).Select(other => other.Bounds).ToArray();
                    var free = obstacles.Any(preferred.Overlaps)
                        ? FindRoom(area, preferred, item.Minimum, obstacles) : preferred;
                    needsWrap |= free is null;
                    var bounds = free ?? preferred;
                    occupied.Add((item, bounds));
                    result[item.Id] = item.Collapsed
                        ? new(bounds.Left, bounds.Top, bounds.Width, Math.Min(area.Height, item.ExpandedHeight))
                        : bounds;
                }
            }

            Dictionary<Item, LayoutRect> Fit(List<Item> cluster)
            {
                var horizontal = FitAxis(cluster, width, area.Width, proximity, horizontal: true);
                var vertical = FitAxis(cluster, height, area.Height, proximity, horizontal: false);
                return cluster.ToDictionary(item => item, item =>
                {
                    var x = horizontal[item.Id];
                    var y = vertical[item.Id];
                    return new LayoutRect(area.Left + x.Start, area.Top + y.Start, x.Size, y.Size);
                });
            }
        }
        if (needsWrap) WrapRows(area, occupied.Select(entry => entry.Item).ToArray(), result);
        return result;
    }

    private static IEnumerable<List<Item>> Clusters(Item[] items, int proximity)
    {
        var visited = new HashSet<Guid>();
        foreach (var first in items)
        {
            if (!visited.Add(first.Id)) continue;
            var cluster = new List<Item> { first };
            for (int i = 0; i < cluster.Count; i++)
            {
                var a = cluster[i].Source;
                foreach (var item in items)
                {
                    if (visited.Contains(item.Id)) continue;
                    var b = item.Source;
                    int dx = Math.Max(a.Left, b.Left) - Math.Min(a.Right, b.Right);
                    int dy = Math.Max(a.Top, b.Top) - Math.Min(a.Bottom, b.Bottom);
                    if ((dx <= proximity && dy < 0) || (dy <= proximity && dx < 0))
                    {
                        visited.Add(item.Id);
                        cluster.Add(item);
                    }
                }
            }
            yield return cluster;
        }
    }

    private readonly record struct Interval(Guid Id, int Start, int Size, int Minimum)
    {
        public int End => Start + Size;
    }

    private static Dictionary<Guid, Interval> FitAxis(List<Item> cluster, int original, int available,
        int proximity, bool horizontal)
    {
        var spans = cluster.Select(item => horizontal
            ? new Interval(item.Id, item.Source.Left, item.Source.Width, item.Minimum.X)
            : new Interval(item.Id, item.Source.Top, item.Source.Height, item.Minimum.Y))
            .OrderBy(span => span.Start).ToArray();
        int start = spans[0].Start, end = spans.Max(span => span.End);
        int extent = end - start;
        if (extent <= available)
        {
            // Translate the entire chain as one unit. Consume empty margins before resizing.
            int leading = Math.Max(0, start), trailing = Math.Max(0, original - end);
            int preferred = leading <= proximity ? leading : trailing <= proximity ? available - extent - trailing :
                (int)Math.Round((available - extent) * (double)leading / Math.Max(1, leading + trailing));
            int offset = Math.Clamp(preferred, 0, available - extent) - start;
            return spans.ToDictionary(span => span.Id, span => span with { Start = span.Start + offset });
        }

        // Preserve order and small gaps. The latest feasible start of each interval is determined
        // by its successors. Overlapping projections (e.g. a column) can share the same space.
        var fitted = new Interval[spans.Length];
        bool Place(double fraction, int gapLimit)
        {
            for (int i = spans.Length - 1; i >= 0; i--)
            {
                var span = spans[i];
                int size = span.Minimum + (int)Math.Round((span.Size - span.Minimum) * fraction);
                int limit = available;
                for (int j = i + 1; j < spans.Length; j++)
                {
                    int gap = spans[j].Start - span.End;
                    if (gap >= 0) limit = Math.Min(limit, fitted[j].Start - Math.Min(gap, gapLimit));
                }
                if (limit < size) return false;
                fitted[i] = span with { Start = limit - size, Size = size };
            }
            return true;
        }

        int gapLimit = Place(0, proximity) ? proximity : 0;
        if (!Place(0, gapLimit))
            return spans.ToDictionary(span => span.Id, span => span with
            {
                Start = Math.Clamp(span.Start - start, 0, available - span.Minimum), Size = span.Minimum
            });

        if (!Place(1, gapLimit))
        {
            double low = 0, high = 1;
            for (int step = 0; step < 20; step++)
            {
                double mid = (low + high) / 2;
                if (Place(mid, gapLimit)) low = mid;
                else high = mid;
            }
            Place(low, gapLimit);
        }

        for (int i = 0; i < spans.Length; i++)
        {
            int earliest = 0;
            for (int j = 0; j < i; j++)
            {
                int gap = spans[i].Start - spans[j].End;
                if (gap >= 0) earliest = Math.Max(earliest, fitted[j].End + Math.Min(gap, gapLimit));
            }
            int preferred = (int)Math.Round((spans[i].Start - start) * (double)(available - fitted[i].Size) /
                Math.Max(1, extent - spans[i].Size));
            fitted[i] = fitted[i] with { Start = Math.Clamp(preferred, earliest, fitted[i].Start) };
        }
        return fitted.ToDictionary(span => span.Id);
    }

    private static LayoutRect? FindRoom(LayoutRect area, LayoutRect preferred, GridPoint minimum, LayoutRect[] obstacles)
    {
        for (int step = 0; step <= 10; step++)
        {
            int width = preferred.Width - (preferred.Width - minimum.X) * step / 10;
            int height = preferred.Height - (preferred.Height - minimum.Y) * step / 10;
            var candidate = new LayoutRect(preferred.Left, preferred.Top, width, height);
            if (LooseIconGrid.FindSpace(area, candidate, obstacles, align: false) is { } free) return free;
        }
        return null;
    }

    // Last resort for a row or column longer than the screen even at minimum size.
    private static void WrapRows(LayoutRect area, Item[] items, Dictionary<Guid, LayoutRect> result)
    {
        int columns = Math.Min(items.Length, area.Width / items.Max(item => item.Minimum.X));
        int rows = (items.Length + columns - 1) / columns;
        int height = area.Height / rows;
        if (height < items.Max(item => item.Minimum.Y)) return;
        int width = area.Width / columns;
        int index = 0;
        foreach (var item in items.OrderBy(item => item.Source.Top).ThenBy(item => item.Source.Left))
        {
            var bounds = result[item.Id];
            result[item.Id] = new(area.Left + index % columns * width, area.Top + index / columns * height,
                Math.Min(width, bounds.Width), item.Collapsed ? bounds.Height : Math.Min(height, bounds.Height));
            index++;
        }
    }
}
