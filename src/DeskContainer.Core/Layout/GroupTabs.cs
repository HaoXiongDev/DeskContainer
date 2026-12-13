namespace DeskContainer.Core;

public sealed class GroupTabSet
{
    public Guid AnchorId { get; set; }
    public Guid ActiveId { get; set; }
    public List<Guid> GroupIds { get; set; } = [];
}

public sealed record GroupWindowLayout(DesktopGroup Anchor, IReadOnlyList<DesktopGroup> Tabs, DesktopGroup Active);

public readonly record struct GroupTabStrip(int Left, int Width, int Visible, int First, int ArrowWidth)
{
    public int Right => Left + Width;

    public static GroupTabStrip Measure(int width, int count, int offset, uint dpi)
    {
        int left = LayoutScale.ToPixels(25, dpi);
        int available = Math.Max(1, width - LayoutScale.ToPixels(8, dpi) - left);
        int preferredWidth = Math.Max(1, LayoutScale.ToPixels(68, dpi));
        int arrow = available / preferredWidth >= count ? 0 : LayoutScale.ToPixels(16, dpi);
        int stripWidth = Math.Max(1, available - 2 * arrow);
        int visible = Math.Min(count, Math.Max(1, stripWidth / preferredWidth));
        return new(left + arrow, stripWidth, visible, Math.Clamp(offset, 0, count - visible), arrow);
    }

    public LayoutRect BoundsFor(int slot, int top, int height)
    {
        int left = Left + Width * slot / Visible;
        return new(left, top, Left + Width * (slot + 1) / Visible - left, height);
    }

    public int IndexAt(int x)
    {
        if (Visible == 0 || x < Left || x >= Right) return -1;
        // Use the same rounding as BoundsFor, including on mixed-DPI monitors.
        return First + ((x - Left + 1) * Visible - 1) / Width;
    }
}

public static class GroupTabs
{
    public const double MergeThreshold = 0.10;

    public static double MergeOverlap(LayoutRect source, LayoutRect target)
    {
        int width = Math.Min(source.Right, target.Right) - Math.Max(source.Left, target.Left);
        int height = Math.Min(source.Bottom, target.Bottom) - Math.Max(source.Top, target.Top);
        if (width <= 0 || height <= 0) return 0;
        double smallerArea = Math.Min((double)source.Width * source.Height, (double)target.Width * target.Height);
        return (double)width * height / smallerArea;
    }

    public static int SelectWindowMergeTargetIndex(IReadOnlyList<LayoutRect> candidates, LayoutRect proposed,
        GridPoint pointer, int currentIndex, int seamMarginPixels)
    {
        // A tracked pointer decides on its own: merging only starts once the cursor really enters a group,
        // so a window whose rectangle already overlaps a neighbor (dragged down from above) keeps its
        // original size and normal snapping until the cursor arrives.
        if (pointer != default) return SelectPointerTargetIndex(candidates, pointer, currentIndex, seamMarginPixels);

        // Legacy callers without a pointer keep the whole-window overlap fallback.
        int bestIndex = -1;
        double bestScore = double.NegativeInfinity;
        for (int i = 0; i < candidates.Count; i++)
        {
            double overlap = MergeOverlap(proposed, candidates[i]);
            double threshold = i == currentIndex ? MergeThreshold * 0.72 : MergeThreshold;
            if (overlap < threshold) continue;
            double score = i == currentIndex ? overlap + 0.08 : overlap;
            if (score > bestScore)
            {
                bestScore = score;
                bestIndex = i;
            }
        }
        return bestIndex;
    }

    private static int SelectPointerTargetIndex(IReadOnlyList<LayoutRect> candidates, GridPoint pointer,
        int currentIndex, int seamMarginPixels)
    {
        bool currentValid = (uint)currentIndex < (uint)candidates.Count;
        if (currentValid && candidates[currentIndex].Contains(pointer)) return currentIndex;

        int pointerHit = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Contains(pointer))
            {
                pointerHit = i;
                break;
            }
        }

        // Keep the active target while the pointer is inside it or within the seam margin of its edges,
        // which absorbs jitter across the seam shared with an adjacent group.
        if (currentValid && NearRect(candidates[currentIndex], pointer, seamMarginPixels)) return currentIndex;
        if (pointerHit >= 0) return pointerHit;

        // The pointer left the merged target for blank desktop: drop the merge and restore normal dragging.
        return -1;
    }

    private static bool NearRect(LayoutRect rect, GridPoint point, int margin) =>
        point.X >= rect.Left - margin && point.X < rect.Right + margin &&
        point.Y >= rect.Top - margin && point.Y < rect.Bottom + margin;

    public static IEnumerable<GroupWindowLayout> Windows(DesktopLayout layout)
    {
        var groups = layout.Groups.ToDictionary(group => group.Id);
        var tabSets = new Dictionary<Guid, GroupTabSet>();
        foreach (var set in layout.TabSets ?? [])
            foreach (Guid id in set.GroupIds) tabSets.Add(id, set);

        foreach (var group in layout.Groups)
        {
            if (!tabSets.TryGetValue(group.Id, out var set)) yield return new(group, [group], group);
            else if (set.AnchorId == group.Id)
                yield return new(group, set.GroupIds.Select(id => groups[id]).ToArray(), groups[set.ActiveId]);
        }
    }

    public static bool IsValid(DesktopLayout layout, IReadOnlySet<Guid> groups)
    {
        if (layout.TabSets is not { Count: > 0 } sets) return true;
        if (layout.SchemaVersion < DesktopLayout.TabSchemaVersion) return false;
        var members = new HashSet<Guid>();
        return sets.All(set => set is not null && set.GroupIds is { Count: >= 2 } &&
            set.GroupIds.Contains(set.AnchorId) && set.GroupIds.Contains(set.ActiveId) &&
            set.GroupIds.All(id => groups.Contains(id) && members.Add(id)));
    }

    public static bool Merge(DesktopLayout layout, Guid sourceId, Guid destinationId)
    {
        if (sourceId == destinationId || !layout.Groups.Any(group => group.Id == sourceId) ||
            !layout.Groups.Any(group => group.Id == destinationId)) return false;
        var source = Find(layout, sourceId);
        var destination = Find(layout, destinationId);
        if (source is not null && source == destination) return false;
        var sets = layout.TabSets ??= [];
        if (destination is null)
        {
            destination = new() { AnchorId = destinationId, GroupIds = [destinationId] };
            sets.Add(destination);
        }
        if (source is null) destination.GroupIds.Add(sourceId);
        else
        {
            destination.GroupIds.AddRange(source.GroupIds);
            sets.Remove(source);
        }
        destination.ActiveId = source?.ActiveId ?? sourceId;
        layout.SchemaVersion = Math.Max(layout.SchemaVersion, DesktopLayout.TabSchemaVersion);
        return true;
    }

    public static bool Select(DesktopLayout layout, Guid id)
    {
        if (Find(layout, id) is not { } set || set.ActiveId == id) return false;
        set.ActiveId = id;
        return true;
    }

    public static bool Reorder(DesktopLayout layout, Guid id, Guid targetId)
    {
        if (id == targetId || Find(layout, id) is not { } set) return false;
        int index = set.GroupIds.IndexOf(targetId);
        if (index < 0) return false;
        set.GroupIds.Remove(id);
        set.GroupIds.Insert(index, id);
        set.ActiveId = id;
        return true;
    }

    public static bool Detach(DesktopLayout layout, Guid id)
    {
        if (Find(layout, id) is not { } set) return false;
        var anchor = layout.Groups.Single(group => group.Id == set.AnchorId);
        int index = set.GroupIds.IndexOf(id);
        set.GroupIds.RemoveAt(index);
        if (id != set.AnchorId) CopyBounds(anchor, layout.Groups.Single(group => group.Id == id));
        else
        {
            set.AnchorId = set.GroupIds[0];
            CopyBounds(anchor, layout.Groups.Single(group => group.Id == set.AnchorId));
        }
        if (id == set.ActiveId) set.ActiveId = set.GroupIds[Math.Min(index, set.GroupIds.Count - 1)];
        if (set.GroupIds.Count == 1)
        {
            layout.TabSets!.Remove(set);
            if (layout.TabSets.Count == 0) layout.TabSets = null;
        }
        return true;
    }

    private static GroupTabSet? Find(DesktopLayout layout, Guid id) =>
        layout.TabSets?.FirstOrDefault(set => set.GroupIds.Contains(id));

    private static void CopyBounds(DesktopGroup source, DesktopGroup target)
    {
        target.MonitorId = source.MonitorId;
        target.X = source.X;
        target.Y = source.Y;
        target.Width = source.Width;
        target.Height = source.Height;
        target.IsCollapsed = source.IsCollapsed;
    }
}
