namespace DeskContainer.Core;

public enum DockItemKind { Explorer, Settings, Applications, Documents, Pictures, ShellItem }

public sealed record DockItem(DockItemKind Kind, string? Target = null);

public static class DockItemOrder
{
    public static bool SameItem(DockItem first, DockItem second) => first.Kind == second.Kind &&
        StringComparer.OrdinalIgnoreCase.Equals(first.Target, second.Target);

    public static List<DockItem> Pin(IReadOnlyList<DockItem> current, IEnumerable<string> paths)
    {
        var items = current.ToList();
        foreach (string path in paths)
        {
            var item = new DockItem(DockItemKind.ShellItem, path);
            if (items.Count < DockSettings.MaximumItems && !string.IsNullOrWhiteSpace(path) &&
                !items.Any(old => SameItem(old, item))) items.Add(item);
        }
        return items;
    }

    public static IEnumerable<DockItem> Reorder(IReadOnlyList<DockItem> current, IReadOnlyList<DockItem> requested) =>
        requested.Where(item => current.Any(old => SameItem(item, old)))
            .Concat(current.Where(item => !requested.Any(old => SameItem(item, old))));
}

public sealed record DockSettings
{
    public const int MaximumItems = 24;

    public bool Enabled { get; init; }
    public bool AutoHide { get; init; }
    public List<DockItem>? Items { get; init; }

    public IReadOnlyList<DockItem> ResolveItems() => Items ??
    [
        new(DockItemKind.Explorer), new(DockItemKind.Settings), new(DockItemKind.Applications),
        new(DockItemKind.Documents), new(DockItemKind.Pictures),
    ];
}
