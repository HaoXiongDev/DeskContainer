namespace DeskContainer.Core;

public readonly record struct DesktopIconArea(string? ParsingName, LayoutRect Bounds);

public static class DesktopTakeoverLayout
{
    public static IEnumerable<string> ReferenceMembers(DesktopGroup group) =>
        group.Members.Where(name => !group.IsMovedItem(name));

    public static bool SameIdentity(DesktopIconPlacement stored, DesktopIconIdentity? identity) =>
        stored.Identity is null || identity is null || stored.Identity == identity;

    public static DesktopIconPlacement? Find(DesktopLayout layout, string name) =>
        layout.DesktopIcons.FirstOrDefault(icon => StringComparer.OrdinalIgnoreCase.Equals(icon.ParsingName, name));

    public static void Put(DesktopLayout layout, DesktopIconPlacement placement)
    {
        var existing = Find(layout, placement.ParsingName);
        if (existing is null) layout.DesktopIcons.Add(placement);
        else layout.DesktopIcons[layout.DesktopIcons.IndexOf(existing)] = placement;
        layout.SchemaVersion = Math.Max(layout.SchemaVersion, DesktopLayout.DesktopIconSchemaVersion);
    }

    public static DesktopIconPlacement InitialPlacement(string name, GridPoint point, DesktopIconIdentity? identity,
        IReadOnlyList<LayoutMonitor> monitors)
    {
        var monitor = monitors.FirstOrDefault(m => m.WorkArea.Contains(point)) ??
            monitors.FirstOrDefault(m => m.Primary) ?? monitors[0];
        return new(name, monitor.Id, (point.X - monitor.WorkArea.Left) * 96d / monitor.Dpi,
            (point.Y - monitor.WorkArea.Top) * 96d / monitor.Dpi, identity);
    }

    public static HashSet<string> CurrentReferences(DesktopLayout layout, Func<string, DesktopIconIdentity?> readIdentity)
    {
        var identities = layout.DesktopIcons.Where(icon => icon.Identity is not null)
            .ToDictionary(icon => icon.ParsingName, icon => icon.Identity!.Value, StringComparer.OrdinalIgnoreCase);
        return layout.Groups.SelectMany(ReferenceMembers)
            .Where(name => !identities.TryGetValue(name, out var stored) || readIdentity(name) == stored)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public static LayoutRect[] ClipAreas(IReadOnlyList<DesktopIconArea> icons, IReadOnlySet<string> grouped) =>
        icons.Where(icon => IsGrouped(icon, grouped) &&
                !icons.Any(other => !IsGrouped(other, grouped) && icon.Bounds.Overlaps(other.Bounds)))
            .Select(icon => icon.Bounds).ToArray();

    private static bool IsGrouped(DesktopIconArea icon, IReadOnlySet<string> grouped) =>
        icon.ParsingName is { } name && grouped.Contains(name);

    public static void AddReference(DesktopLayout layout, DesktopGroup target, string name)
    {
        foreach (var group in layout.Groups)
        {
            group.MovedItems.RemoveAll(item => StringComparer.OrdinalIgnoreCase.Equals(item.CurrentPath, name));
            if (group.Id != target.Id)
                group.Members.RemoveAll(member => StringComparer.OrdinalIgnoreCase.Equals(member, name));
        }
        if (!target.Members.Contains(name, StringComparer.OrdinalIgnoreCase)) target.Members.Add(name);
    }

    public static bool MoveReference(DesktopLayout layout, Guid? targetId, string name, string? before)
    {
        var target = layout.Groups.FirstOrDefault(group => group.Id == targetId);
        if (target is not null && StringComparer.OrdinalIgnoreCase.Equals(before, name)) return false;
        foreach (var group in layout.Groups)
            group.Members.RemoveAll(member => StringComparer.OrdinalIgnoreCase.Equals(member, name));
        if (target is not null)
        {
            int index = before is null ? -1 : target.Members.FindIndex(member => StringComparer.OrdinalIgnoreCase.Equals(member, before));
            target.Members.Insert(index < 0 ? target.Members.Count : index, name);
        }
        return true;
    }

    public static void SortMembers(DesktopGroup group, Func<string, string?> displayName) =>
        group.Members = group.Members.OrderBy(name => displayName(name) ?? Path.GetFileName(name),
            StringComparer.CurrentCultureIgnoreCase).ToList();
}
