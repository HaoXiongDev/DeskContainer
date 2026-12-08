namespace DeskContainer.Core;

public enum DockItemKind { Explorer, Settings, Applications, Documents, Pictures, ShellItem }

public sealed record DockItem(DockItemKind Kind, string? Target = null);

public sealed record DockSettings
{
    public const int MaximumItems = 24;
    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public bool Enabled { get; init; }
    public bool AutoHide { get; init; }
    public List<DockItem>? Items { get; init; }

    public IReadOnlyList<DockItem> ResolveItems() => Items ??
    [
        new(DockItemKind.Explorer), new(DockItemKind.Settings), new(DockItemKind.Applications),
        new(DockItemKind.Documents), new(DockItemKind.Pictures),
    ];
}
