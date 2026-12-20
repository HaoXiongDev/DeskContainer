using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public sealed unsafe partial class DesktopShellMenu
{
    private const uint ItemBitmap = 0x80, Submenu = 0x04;
    private readonly Func<DesktopShellMenu?>? _createBitmapSource;
    private DesktopShellMenu? _bitmapSource;
    private readonly Dictionary<nint, MenuEntry> _localSubmenus = [];
    private nint _bitmapMenu;

    [StructLayout(LayoutKind.Sequential)]
    private struct MenuItemInfo
    {
        public uint Size, Mask, Type, State, Id;
        public nint Submenu, Checked, Unchecked;
        public nuint Data;
        public nint Text;
        public uint TextLength;
        public nint Bitmap;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Type, Width, Height, Stride;
        public ushort Planes, BitsPerPixel;
        public nint Bits;
    }

    private readonly record struct MenuEntry(int Position, nint Bitmap, nint Submenu, string Caption);

    private void AttachLocalBitmaps(nint menu, bool extended, bool allowRename)
    {
        if (_createBitmapSource is null) return;
        _bitmapSource ??= _createBitmapSource();
        if (_bitmapSource is null) return;
        _bitmapMenu = Win32.CreatePopupMenu();
        if (_bitmapMenu == 0) return;
        try { _bitmapSource.Populate(_bitmapMenu, extended, allowRename); }
        catch (DesktopShellException)
        {
            Win32.DestroyMenu(_bitmapMenu);
            _bitmapMenu = 0;
            return;
        }
        MergeMenuBitmaps(menu, _bitmapMenu);
    }

    private void RefreshLocalSubmenu(nint menu, nint lp)
    {
        if (_bitmapSource is null || !_localSubmenus.TryGetValue(menu, out var source)) return;
        nint localPosition = (lp & ~0xFFFF) | (nint)(uint)source.Position;
        _bitmapSource.ForwardCore(0x0117, (nuint)source.Submenu, localPosition);
        MergeMenuBitmaps(menu, source.Submenu);
    }

    private void MergeMenuBitmaps(nint menu, nint source)
    {
        var remote = ReadEntries(menu);
        var local = ReadEntries(source).GroupBy(item => item.Caption, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        var replacements = new Dictionary<int, nint>();
        foreach (var item in remote)
        {
            if (!local.TryGetValue(item.Caption, out var match)) continue;
            if (item.Submenu != 0 && match.Submenu != 0)
            {
                _localSubmenus[item.Submenu] = match;
                MergeMenuBitmaps(item.Submenu, match.Submenu);
            }
            if (LooksLikeBitmap(match.Bitmap) && item.Bitmap != -1)
                replacements[item.Position] = match.Bitmap;
        }

        foreach (var item in remote)
        {
            if (replacements.TryGetValue(item.Position, out nint bitmap))
            {
                SetBitmap(menu, item.Position, bitmap);
                continue;
            }

            if (!TryGetDib(item.Bitmap, out var flattened) || !HasOpaqueDarkCorners(flattened)) continue;
            foreach (var other in remote)
            {
                if (!replacements.TryGetValue(other.Position, out nint replacement) ||
                    !TryGetDib(other.Bitmap, out var duplicate) || !SamePixels(flattened, duplicate)) continue;
                bitmap = replacement;
                break;
            }

            // An unmatched opaque DIB has no recoverable alpha. Leave the Shell command
            // and its label available even when that extension supplies no local artwork.
            SetBitmap(menu, item.Position, bitmap);
        }
    }

    private static List<MenuEntry> ReadEntries(nint menu)
    {
        var items = new List<MenuEntry>();
        for (int index = 0; index < GetMenuItemCount(menu); index++)
        {
            var info = new MenuItemInfo { Size = (uint)sizeof(MenuItemInfo), Mask = ItemBitmap | Submenu };
            if (GetMenuItemInfo(menu, (uint)index, 1, ref info) == 0) continue;
            string caption = NormalizedLabel(menu, index);
            if (caption.Length != 0) items.Add(new(index, info.Bitmap, info.Submenu, caption));
        }
        return items;
    }

    private static void SetBitmap(nint menu, int position, nint bitmap)
    {
        var info = new MenuItemInfo { Size = (uint)sizeof(MenuItemInfo), Mask = ItemBitmap, Bitmap = bitmap };
        SetMenuItemInfo(menu, (uint)position, 1, in info);
    }

    private static bool LooksLikeBitmap(nint bitmap) => bitmap != -1 && (nuint)bitmap > 16;

    private static bool TryGetDib(nint bitmap, out BitmapInfo info)
    {
        info = default;
        return LooksLikeBitmap(bitmap) && GetObject(bitmap, sizeof(BitmapInfo), out info) == sizeof(BitmapInfo) &&
            info.Bits != 0 && info.BitsPerPixel == 32 && info.Width is > 0 and <= 128 && info.Height is > 0 and <= 128 &&
            info.Stride >= info.Width * sizeof(uint) && info.Stride <= 128 * sizeof(uint);
    }

    private static bool HasOpaqueDarkCorners(BitmapInfo icon)
    {
        int pitch = icon.Stride / sizeof(uint);
        var pixels = new ReadOnlySpan<uint>((void*)icon.Bits, pitch * icon.Height);
        uint corner = pixels[0];
        if ((corner & 0xFFE0E0E0) != 0xFF000000 ||
            pixels[icon.Width - 1] != corner || pixels[(icon.Height - 1) * pitch] != corner ||
            pixels[(icon.Height - 1) * pitch + icon.Width - 1] != corner) return false;

        for (int y = 0; y < icon.Height; y++)
            foreach (uint pixel in pixels.Slice(y * pitch, icon.Width))
                if ((pixel >> 24) != 255) return false;
        return true;
    }

    private static bool SamePixels(BitmapInfo first, BitmapInfo second) =>
        first.Width == second.Width && first.Height == second.Height && first.Stride == second.Stride &&
        new ReadOnlySpan<byte>((void*)first.Bits, first.Stride * first.Height)
            .SequenceEqual(new ReadOnlySpan<byte>((void*)second.Bits, second.Stride * second.Height));

    [LibraryImport("user32.dll", EntryPoint = "GetMenuItemInfoW")]
    private static partial int GetMenuItemInfo(nint menu, uint item, int byPosition, ref MenuItemInfo info);
    [LibraryImport("user32.dll", EntryPoint = "SetMenuItemInfoW")]
    private static partial int SetMenuItemInfo(nint menu, uint item, int byPosition, in MenuItemInfo info);
    [LibraryImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static partial int GetObject(nint objectHandle, int length, out BitmapInfo info);
}
