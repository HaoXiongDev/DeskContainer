using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed record TakeoverDesktopItem(string Name, Win32.Point? Position, DesktopIconIdentity? Identity);

internal static class DesktopTakeoverLayout
{
    public static IEnumerable<string> ReferenceMembers(DesktopGroup group) =>
        group.Members.Where(name => !group.IsMovedItem(name));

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
}
