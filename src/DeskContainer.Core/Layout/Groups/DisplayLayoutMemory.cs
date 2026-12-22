namespace DeskContainer.Core;

// Active placements live in DesktopLayout.Groups so all existing edit paths update one source of truth.
public sealed class DisplayLayoutMemory
{
    public required LayoutMonitor[] Active { get; set; }
    public List<DisplayProfile> Profiles { get; init; } = [];

    public static bool Matches(IReadOnlyList<LayoutMonitor> left, IReadOnlyList<LayoutMonitor> right) =>
        left.Count == right.Count && left.All(a => right.Any(b =>
            a.Id == b.Id && a.Bounds == b.Bounds && a.Dpi == b.Dpi && a.Primary == b.Primary));

    public static bool Activate(DesktopLayout layout, IReadOnlyList<LayoutMonitor> monitors,
        Func<GroupWindowLayout, LayoutMonitor, GridPoint> minimumFor, bool collapseEnabled, int gapDip)
    {
        if (layout.DisplayMemory is not { } memory)
        {
            layout.DisplayMemory = new() { Active = monitors.ToArray() };
            layout.SchemaVersion = Math.Max(layout.SchemaVersion, DesktopLayout.DisplayMemorySchemaVersion);
            return true;
        }
        if (Matches(memory.Active, monitors)) return false;

        var previous = memory.Active;
        var target = memory.Profiles.Find(profile => Matches(profile.Monitors, monitors));
        if (target is not null) memory.Profiles.Remove(target);
        memory.Profiles.Add(new(previous, layout.Groups.ToDictionary(group => group.Id, group =>
            new SavedGroupBounds(group.MonitorId, group.X, group.Y, group.Width, group.Height, group.IsCollapsed))));
        memory.Active = monitors.ToArray();

        var inherited = new Dictionary<Guid, LayoutMonitor>();
        foreach (var group in layout.Groups)
        {
            if (target is not null && target.Groups.TryGetValue(group.Id, out var saved))
            {
                group.MonitorId = saved.MonitorId;
                group.X = saved.X;
                group.Y = saved.Y;
                group.Width = saved.Width;
                group.Height = saved.Height;
                group.IsCollapsed = saved.IsCollapsed;
            }
            else inherited.Add(group.Id, GroupPlacement.MonitorFor(group, previous));
        }

        // Seed only new windows. Existing placements must survive temporary work area constraints.
        if (inherited.Count == 0) return true;
        foreach (var batch in GroupTabs.Windows(layout).GroupBy(window => GroupPlacement.MonitorFor(window.Anchor, monitors)))
        {
            var monitor = batch.Key;
            if (!batch.Any(window => inherited.ContainsKey(window.Anchor.Id))) continue;
            // Reserve restored windows before finding space for groups added in another profile.
            var inputs = batch.OrderBy(window => inherited.ContainsKey(window.Anchor.Id))
                .Select(window => new GroupPlacementInput(window.Anchor,
                    inherited.GetValueOrDefault(window.Anchor.Id, monitor), minimumFor(window, monitor))).ToArray();
            var plan = AdaptiveGroupLayout.Arrange(inputs, monitor, collapseEnabled, gapDip,
                target is null ? null : inherited.Keys.ToHashSet());
            foreach (var window in batch)
            {
                var group = window.Anchor;
                if (!inherited.ContainsKey(group.Id)) continue;
                var bounds = plan[group.Id];
                GroupPlacement.StoreBounds(group, bounds, monitors, new(bounds.Left, bounds.Top));
            }
        }
        return true;
    }

    public bool IsValid()
    {
        if (!ValidMonitors(Active) || Profiles is null) return false;
        var seen = new List<LayoutMonitor[]> { Active };
        foreach (var profile in Profiles)
        {
            if (profile is null || !ValidMonitors(profile.Monitors) ||
                seen.Any(existing => Matches(existing, profile.Monitors)) || profile.Groups is null ||
                profile.Groups.Count > 100 || profile.Groups.Values.Any(bounds => bounds is null ||
                    bounds.MonitorId is null || !(Math.Abs(bounds.X) <= 100000 && Math.Abs(bounds.Y) <= 100000 &&
                    bounds.Width >= GroupGridLayout.MinimumWidthDip && bounds.Width <= 10000 && bounds.Height >= 100 && bounds.Height <= 10000)))
                return false;
            seen.Add(profile.Monitors);
        }
        return true;
    }

    public static bool ValidMonitors(LayoutMonitor[] monitors) =>
        monitors is { Length: > 0 } && monitors.All(m => m is not null && !string.IsNullOrWhiteSpace(m.Id) &&
            m.Dpi > 0 && m.WorkArea.Width > 0 && m.WorkArea.Height > 0 && m.Bounds.Width > 0 && m.Bounds.Height > 0) &&
        monitors.Count(m => m.Primary) == 1 && monitors.DistinctBy(m => m.Id).Count() == monitors.Length;
}

public sealed record DisplayProfile(LayoutMonitor[] Monitors, Dictionary<Guid, SavedGroupBounds> Groups);
public sealed record SavedGroupBounds(string MonitorId, double X, double Y, double Width, double Height, bool IsCollapsed);
