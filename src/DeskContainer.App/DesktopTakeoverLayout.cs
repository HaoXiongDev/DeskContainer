using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed record TakeoverDesktopItem(string Name, Win32.Point? Position, DesktopIconIdentity? Identity);

internal static class DesktopTakeoverLayout
{
    public static bool SameIdentity(DesktopIconPlacement stored, TakeoverDesktopItem item) =>
        stored.Identity is null || item.Identity is null || stored.Identity == item.Identity;

    public static DesktopIconPlacement? Find(DesktopLayout layout, string name) =>
        layout.DesktopIcons.FirstOrDefault(icon => StringComparer.OrdinalIgnoreCase.Equals(icon.ParsingName, name));

    public static void Put(DesktopLayout layout, DesktopIconPlacement placement)
    {
        var existing = Find(layout, placement.ParsingName);
        if (existing is null) layout.DesktopIcons.Add(placement);
        else layout.DesktopIcons[layout.DesktopIcons.IndexOf(existing)] = placement;
        layout.SchemaVersion = DesktopLayout.CurrentSchemaVersion;
    }

    public static bool Reconcile(DesktopLayout layout, IReadOnlyDictionary<string, TakeoverDesktopItem> items,
        Func<TakeoverDesktopItem, DesktopIconPlacement> initialPlacement)
    {
        bool changed = false;
        var byIdentity = items.Values.Where(item => item.Identity.HasValue)
            .GroupBy(item => item.Identity!.Value).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        var tracked = layout.DesktopIcons.Select(icon => icon.ParsingName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < layout.DesktopIcons.Count; index++)
        {
            var stored = layout.DesktopIcons[index];
            if (items.TryGetValue(stored.ParsingName, out var current) && SameIdentity(stored, current))
            {
                if (stored.Identity is null && current.Identity is not null)
                {
                    layout.DesktopIcons[index] = stored with { Identity = current.Identity };
                    changed = true;
                }
                continue;
            }
            if (stored.Identity is not { } identity || !byIdentity.TryGetValue(identity, out var renamed) ||
                tracked.Contains(renamed.Name) || layout.Groups.Any(group => group.Members.Contains(renamed.Name, StringComparer.OrdinalIgnoreCase)))
                continue;

            layout.DesktopIcons[index] = stored with { ParsingName = renamed.Name };
            tracked.Remove(stored.ParsingName);
            tracked.Add(renamed.Name);
            foreach (var group in layout.Groups)
                for (int member = 0; member < group.Members.Count; member++)
                    if (StringComparer.OrdinalIgnoreCase.Equals(group.Members[member], stored.ParsingName))
                        group.Members[member] = renamed.Name;
            changed = true;
        }

        foreach (var item in items.Values)
        {
            if (!tracked.Add(item.Name)) continue;
            layout.DesktopIcons.Add(initialPlacement(item));
            changed = true;
        }
        if (changed) layout.SchemaVersion = DesktopLayout.CurrentSchemaVersion;
        return changed;
    }
}
