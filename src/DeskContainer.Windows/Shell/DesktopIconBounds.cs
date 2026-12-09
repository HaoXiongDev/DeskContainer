using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public readonly record struct DesktopIconBounds(string? ParsingName, Win32.Rect Bounds);

public sealed partial class DesktopShellSession
{
    private static readonly Guid AccessibleInterface = new("618736E0-3C3D-11CF-810C-00AA00389B71");

    [LibraryImport("oleacc.dll")]
    private static partial int AccessibleObjectFromWindow(nint window, uint objectId, in Guid iid, out nint instance);

    /// <summary>Matches native item bounds in physical screen pixels to their Shell identities.</summary>
    public unsafe IReadOnlyList<DesktopIconBounds>? ReadIconBounds(DesktopIconViewState expected)
    {
        if (ReadIconViewState() != expected) return null;
        var snapshot = ReadSnapshot();
        if (snapshot.Failures.Count != 0) return null;

        const uint clientObject = 0xFFFFFFFC;
        int resultCode = AccessibleObjectFromWindow(expected.IconWindow, clientObject, in AccessibleInterface, out nint accessible);
        if (resultCode < 0 || accessible == 0)
        {
            ComVtbl.Release(accessible);
            return null;
        }

        nint previousDpi = Win32.SetThreadDpiAwarenessContext((nint)(-4)); // Per monitor aware v2.
        try
        {
            nint* methods = *(nint**)accessible;
            var getChildCount = (delegate* unmanaged[Stdcall]<nint, int*, int>)methods[8];
            var getLocation = (delegate* unmanaged[Stdcall]<nint, int*, int*, int*, int*, ChildVariant, int>)methods[22];
            int count = 0;
            int countResult = getChildCount(accessible, &count);
            if (countResult != 0 || count < snapshot.Items.Count || count > 10_000) return null;
            var bounds = new List<Win32.Rect>(count);
            for (int i = 0; i < count; i++)
            {
                int left = 0, top = 0, width = 0, height = 0;
                int hr = getLocation(accessible, &left, &top, &width, &height, new ChildVariant(i + 1));
                const int invalidArgument = unchecked((int)0x80070057);
                // Some desktop list views report a trailing MSAA child without a native item.
                if (hr == invalidArgument && i == count - 1 && bounds.Count == snapshot.Items.Count) break;
                if (hr < 0) return null;
                if (hr != 0 || width <= 0 || height <= 0) continue;
                bounds.Add(new(left, top, width, height));
            }

            // MSAA and IFolderView enumeration orders can differ. Unmatched and ambiguous
            // rectangles still participate in overlap checks as native items.
            var names = new string?[bounds.Count];
            var conflicts = new bool[bounds.Count];
            foreach (var item in snapshot.Items)
            {
                if (item.X is not int x || item.Y is not int y) continue;
                // Explorer positions the image separately from its accessibility frame.
                var point = DesktopCoordinates.ViewToScreen(expected.ViewWindow, new(x + 8, y + 8));
                int match = -1;
                for (int i = 0; i < bounds.Count; i++)
                {
                    var rect = bounds[i];
                    if (point.X < rect.Left || point.X >= rect.Right || point.Y < rect.Top || point.Y >= rect.Bottom)
                        continue;
                    if (match >= 0)
                    {
                        conflicts[match] = true;
                        conflicts[i] = true;
                    }
                    else match = i;
                }
                if (match < 0) continue;
                if (names[match] is not null) conflicts[match] = true;
                names[match] = item.ParsingName;
            }
            var result = new List<DesktopIconBounds>(bounds.Count);
            for (int i = 0; i < bounds.Count; i++)
                result.Add(new(conflicts[i] ? null : names[i], bounds[i]));
            var confirmation = ReadSnapshot();
            if (ReadIconViewState() != expected || confirmation.Failures.Count != 0 ||
                confirmation.Items.Count != snapshot.Items.Count)
                return null;
            var current = new Dictionary<string, DesktopItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in confirmation.Items)
                if (!current.TryAdd(item.ParsingName, item)) return null;
            return snapshot.Items.All(item => current.TryGetValue(item.ParsingName, out var now) && now.X == item.X && now.Y == item.Y)
                ? result : null;
        }
        finally
        {
            if (previousDpi != 0) Win32.SetThreadDpiAwarenessContext(previousDpi);
            ComVtbl.Release(accessible);
        }
    }

    // VARIANT uses a 16-byte union on x64. VT_I4 is sufficient for MSAA child IDs.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private readonly struct ChildVariant(int id)
    {
        [FieldOffset(0)] public readonly ushort Type = 3;
        [FieldOffset(8)] public readonly int Id = id;
    }
}
