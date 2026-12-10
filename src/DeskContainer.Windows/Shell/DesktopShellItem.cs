using System.ComponentModel;
using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public sealed class DesktopItemVisual : SafeHandle
{
    public string DisplayName { get; }
    public string TypeName { get; }
    public nint Icon => DangerousGetHandle();
    public override bool IsInvalid => handle == 0;

    internal DesktopItemVisual(string displayName, nint icon, string typeName = "") : base(0, ownsHandle: true)
    {
        DisplayName = displayName;
        TypeName = typeName;
        SetHandle(icon);
    }

    protected override bool ReleaseHandle() => Win32.DestroyIcon(handle) != 0;
}

public static unsafe partial class DesktopShellItem
{
    private static readonly Guid ImageListId = new("46EB5926-582E-4017-9FDF-E8998DAA0950");
    private const uint OverlayFlags = 0x020 | 0x040; // SHGFI_ADDOVERLAYS | SHGFI_OVERLAYINDEX
    private const uint FileVisualFlags = 0x008 | 0x100 | 0x200 | 0x400 | OverlayFlags;
    private const int ImageIndexMask = 0x00FFFFFF;
    private static readonly Lazy<int> ShortcutOverlay = new(() => SHGetIconOverlayIndex(0, 0x0FFFFFFE)); // IDO_SHGIOI_LINK

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo
    {
        public nint Icon;
        public int IconIndex;
        public uint Attributes;
        public fixed char DisplayName[260];
        public fixed char TypeName[80];
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHParseDisplayName", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int ParseDisplayName(string name, nint binding, out nint pidl, uint attributes, out uint actual);

    [LibraryImport("shell32.dll", EntryPoint = "SHGetFileInfoW")]
    private static partial nint GetFileInfo(nint pidl, uint attributes, out FileInfo info, uint size, uint flags);

    [LibraryImport("shell32.dll", EntryPoint = "SHGetIconOverlayIndexW")]
    private static partial int SHGetIconOverlayIndex(nint iconPath, int iconIndex);

    [LibraryImport("shell32.dll")]
    private static partial int SHGetImageList(int size, in Guid interfaceId, out nint images);

    [LibraryImport("comctl32.dll")]
    private static partial nint ImageList_GetIcon(nint images, int index, uint flags);

    public static DesktopItemVisual LoadVisual(string parsingName) => LoadVisual(parsingName, 48);

    public static DesktopItemVisual LoadVisual(string parsingName, double iconSizeDip) =>
        LoadVisual(parsingName, iconSizeDip, showShortcutArrow: true);

    public static DesktopItemVisual LoadVisual(string parsingName, double iconSizeDip, bool showShortcutArrow) =>
        LoadVisual(parsingName, index => LoadSizedIcon(index, iconSizeDip), showShortcutArrow);

    public static DesktopItemVisual LoadDesktopVisual(string parsingName, int iconPixels)
    {
        using var loader = new DesktopIconLoader(iconPixels);
        return loader.Load(parsingName);
    }

    public sealed class DesktopIconLoader(int iconPixels, bool showShortcutArrow) : IDisposable
    {
        private GroupBitmap? _jumbo;
        private GroupBitmap? _scaled;
        private int _jumboSize;
        private bool _disposed;

        public DesktopIconLoader(int iconPixels) : this(iconPixels, showShortcutArrow: true) { }

        public DesktopItemVisual Load(string parsingName)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return LoadVisual(parsingName, index => LoadDesktopSizedIcon(index, iconPixels, this), showShortcutArrow);
        }

        internal bool ReadJumbo(nint icon, int size)
        {
            if (_jumbo is null || _jumboSize != size)
            {
                _jumbo?.Dispose();
                _jumbo = new GroupBitmap(size, size);
                _jumboSize = size;
            }
            return HasFullSizeArtwork(icon, size, _jumbo);
        }

        internal nint Downsample()
        {
            if (_jumbo is null || iconPixels <= 0 || iconPixels >= _jumboSize) return 0;
            if (!_jumbo.Pixels.ContainsAnyInRange(0x01000000u, 0xFFFFFFFFu)) return 0;
            _scaled ??= new GroupBitmap(iconPixels, iconPixels);
            ScaleArtwork(_jumbo.Pixels, _jumboSize, _scaled.Pixels, iconPixels);
            var maskBytes = new byte[((iconPixels + 15) / 16) * 2 * iconPixels];
            fixed (byte* bits = maskBytes)
            {
                nint mask = CreateBitmap(iconPixels, iconPixels, 1, 1, bits);
                if (mask == 0) return 0;
                try
                {
                    var info = new IconInfo { IsIcon = 1, Mask = mask, Color = _scaled.Bitmap };
                    return CreateIconIndirect(in info);
                }
                finally { Win32.DeleteObject(mask); }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _scaled?.Dispose();
            _jumbo?.Dispose();
        }
    }

    private static DesktopItemVisual LoadVisual(string parsingName, Func<int, nint> loadIcon, bool showShortcutArrow)
    {
        int hr = ParseDisplayName(parsingName, 0, out nint pidl, 0, out _);
        if (hr < 0) throw new DesktopShellException("SHParseDisplayName", hr);
        try
        {
            if (GetFileInfo(pidl, 0, out var info, (uint)sizeof(FileInfo), FileVisualFlags) == 0 || info.Icon == 0)
                throw new InvalidOperationException("无法获取桌面项目图标。" + parsingName);
            string displayName = new(info.DisplayName);
            string typeName = new(info.TypeName);
            nint fallback = info.Icon;
            try
            {
                int overlay = (int)((uint)info.IconIndex >> 24);
                bool omitShortcut = !showShortcutArrow && overlay != 0 && overlay == ShortcutOverlay.Value;
                nint icon = loadIcon(omitShortcut ? info.IconIndex & ImageIndexMask : info.IconIndex);
                if (icon != 0) return new(displayName, icon, typeName);
                if (omitShortcut && GetFileInfo(pidl, 0, out var withoutOverlay, (uint)sizeof(FileInfo),
                    FileVisualFlags & ~OverlayFlags) != 0 && withoutOverlay.Icon != 0)
                    return new(displayName, withoutOverlay.Icon, typeName);
                fallback = 0;
                return new(displayName, info.Icon, typeName);
            }
            finally { if (fallback != 0) Win32.DestroyIcon(fallback); }
        }
        finally { NativeMethods.CoTaskMemFree(pidl); }
    }

    private static nint LoadSizedIcon(int shellIconIndex, double iconSizeDip)
    {
        int size = iconSizeDip switch
        {
            <= 16 => 1, // SHIL_SMALL
            <= 32 => 0, // SHIL_LARGE
            <= 48 => 2, // SHIL_EXTRALARGE
            _ => 4, // SHIL_JUMBO
        };
        if (SHGetImageList(size, in ImageListId, out nint images) < 0 || images == 0) return 0;
        try
        {
            return ExtractImageListIcon(images, shellIconIndex);
        }
        finally { ComVtbl.Release(images); }
    }

    private static readonly int[] DesktopImageLists = [1, 0, 2, 4];

    [LibraryImport("comctl32.dll")]
    private static partial int ImageList_GetIconSize(nint images, out int width, out int height);

    private static nint LoadDesktopSizedIcon(int index, int target, DesktopIconLoader loader)
    {
        nint best = 0;
        int bestScore = int.MaxValue;
        try
        {
            foreach (int list in DesktopImageLists)
            {
                if (SHGetImageList(list, in ImageListId, out nint images) < 0 || images == 0) continue;
                try
                {
                    if (ImageList_GetIconSize(images, out int width, out _) == 0 || width <= 0) continue;
                    int score = Math.Abs(target - width) * (width < target ? 2 : 1);
                    // A full jumbo image is a better source for a large zoom. Some legacy
                    // icons are small pictures in the corner of a transparent jumbo frame.
                    bool jumbo = list == 4;
                    if (jumbo && target <= width / 4) continue;
                    if (score >= bestScore && !jumbo) continue;
                    nint icon = ExtractImageListIcon(images, index);
                    if (icon == 0) continue;
                    if (jumbo && !loader.ReadJumbo(icon, width))
                    {
                        Win32.DestroyIcon(icon);
                        continue;
                    }
                    if (jumbo && loader.Downsample() is var scaled && scaled != 0)
                    {
                        Win32.DestroyIcon(icon);
                        icon = scaled;
                    }
                    if (best != 0) Win32.DestroyIcon(best);
                    best = icon;
                    bestScore = score;
                    if (score == 0) break;
                }
                finally { ComVtbl.Release(images); }
            }
            nint result = best;
            best = 0;
            return result;
        }
        finally { if (best != 0) Win32.DestroyIcon(best); }
    }

    private static nint ExtractImageListIcon(nint images, int index) =>
        ImageList_GetIcon(images, index & ImageIndexMask, 1u | (((uint)index >> 24) << 8));

    private static bool HasFullSizeArtwork(nint icon, int size, GroupBitmap bitmap)
    {
        bitmap.Pixels.Clear();
        if (Win32.DrawIconEx(bitmap.Dc, 0, 0, icon, size, size, 0, 0, 3) == 0) return false;
        Win32.GdiFlush();
        int left = size, top = size, right = -1, bottom = -1;
        var pixels = bitmap.Pixels;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                if (pixels[y * size + x] == 0) continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        return Math.Max(right - left + 1, bottom - top + 1) >= size * 3 / 4;
    }

    private static void ScaleArtwork(ReadOnlySpan<uint> source, int sourceSize, Span<uint> output, int targetSize)
    {
        // Average source coverage in premultiplied ARGB space to avoid halos at transparent edges.
        int totalWeight = sourceSize * sourceSize;
        for (int y = 0; y < targetSize; y++)
            for (int x = 0; x < targetSize; x++)
            {
                int left = x * sourceSize, right = left + sourceSize;
                int top = y * sourceSize, bottom = top + sourceSize;
                int alpha = 0, red = 0, green = 0, blue = 0;
                for (int sy = top / targetSize; sy * targetSize < bottom; sy++)
                    for (int sx = left / targetSize; sx * targetSize < right; sx++)
                    {
                        int weight = (Math.Min(bottom, (sy + 1) * targetSize) - Math.Max(top, sy * targetSize)) *
                            (Math.Min(right, (sx + 1) * targetSize) - Math.Max(left, sx * targetSize));
                        uint pixel = source[sy * sourceSize + sx];
                        alpha += (int)(pixel >> 24) * weight;
                        red += (int)((pixel >> 16) & 255) * weight;
                        green += (int)((pixel >> 8) & 255) * weight;
                        blue += (int)(pixel & 255) * weight;
                    }
                output[y * targetSize + x] = (uint)((alpha / totalWeight << 24) | (red / totalWeight << 16) |
                    (green / totalWeight << 8) | (blue / totalWeight));
            }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo { public int IsIcon; public uint HotspotX, HotspotY; public nint Mask, Color; }

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, byte* bits);

    [LibraryImport("user32.dll")]
    private static partial nint CreateIconIndirect(in IconInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct ExecuteInfo
    {
        public uint Size, Mask;
        public nint Owner;
        public char* Verb;
        public nint File, Parameters, Directory;
        public int Show;
        public nint Instance, IdList, Class, ClassKey;
        public uint HotKey;
        public nint IconOrMonitor, Process;
    }

    [LibraryImport("shell32.dll", EntryPoint = "ShellExecuteExW", SetLastError = true)]
    private static partial int ShellExecuteEx(ref ExecuteInfo info);

    public static void Invoke(string parsingName, nint owner, bool properties)
    {
        int hr = ParseDisplayName(parsingName, 0, out nint pidl, 0, out _);
        if (hr < 0) throw new DesktopShellException("SHParseDisplayName", hr);
        try
        {
            fixed (char* verb = properties ? "properties" : null)
            {
                var info = new ExecuteInfo
                {
                    Size = (uint)sizeof(ExecuteInfo), Mask = (properties ? 0xCu : 0x4u) | 0x400,
                    Owner = owner, Verb = verb, IdList = pidl, Show = 1,
                };
                if (ShellExecuteEx(ref info) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
        finally { NativeMethods.CoTaskMemFree(pidl); }
    }
}
