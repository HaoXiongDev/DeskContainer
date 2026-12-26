using System.ComponentModel;
using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public sealed class DesktopItemVisual : SafeHandle
{
    public string DisplayName { get; }
    public string TypeName { get; }
    internal byte[]? ReliefPixels { get; set; }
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
    private const uint ItemInfoFlags = 0x008 | 0x200 | 0x400; // PIDL, display name and type name
    private const uint IconFlag = 0x100, SystemIconIndex = 0x4000;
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
        private nint _imaging;
        private uint[] _jumbo = [];
        private (int List, nint Images, int Width)[]? _imageLists;
        private bool _disposed;

        public DesktopIconLoader(int iconPixels) : this(iconPixels, showShortcutArrow: true) { }

        public DesktopItemVisual Load(string parsingName)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return LoadVisual(parsingName, index => LoadDesktopSizedIcon(index, iconPixels, this), showShortcutArrow);
        }

        internal (int List, nint Images, int Width)[] GetImageLists()
        {
            if (_imageLists is not null) return _imageLists;
            var lists = new List<(int List, nint Images, int Width)>(DesktopImageLists.Length);
            foreach (int list in DesktopImageLists)
            {
                if (SHGetImageList(list, in ImageListId, out nint images) < 0 || images == 0) continue;
                if (ImageList_GetIconSize(images, out int width, out _) == 0 || width <= 0)
                {
                    ComVtbl.Release(images);
                    continue;
                }
                lists.Add((list, images, width));
            }
            return _imageLists = [.. lists];
        }

        internal bool ReadJumbo(nint icon, int size)
        {
            if (_imaging == 0) _imaging = WicIcons.CreateFactory();
            if (_jumbo.Length < size * size) _jumbo = new uint[size * size];
            try { return WicIcons.IsFullArtwork(_imaging, icon, size, _jumbo); }
            catch (COMException) { return false; }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_imageLists is { } lists)
            {
                foreach ((_, nint images, _) in lists) ComVtbl.Release(images);
                _imageLists = null;
            }
            ComVtbl.Release(_imaging);
        }
    }

    private static DesktopItemVisual LoadVisual(string parsingName, Func<int, nint> loadIcon, bool showShortcutArrow)
    {
        int hr = ParseDisplayName(parsingName, 0, out nint pidl, 0, out _);
        if (hr < 0) throw new DesktopShellException("SHParseDisplayName", hr);
        try
        {
            // The system image list is borrowed. Only the HICON returned in SHFILEINFO is ours.
            bool indexed = GetFileInfo(pidl, 0, out var info, (uint)sizeof(FileInfo),
                ItemInfoFlags | SystemIconIndex | IconFlag | OverlayFlags) != 0;
            try
            {
                if (indexed)
                {
                    int overlay = (int)((uint)info.IconIndex >> 24);
                    bool omitShortcut = !showShortcutArrow && overlay != 0 && overlay == ShortcutOverlay.Value;
                    nint icon = loadIcon(omitShortcut ? info.IconIndex & ImageIndexMask : info.IconIndex);
                    if (icon != 0) return new(new string(info.DisplayName), icon, new string(info.TypeName));
                    if (!omitShortcut && info.Icon != 0)
                    {
                        var visual = new DesktopItemVisual(new string(info.DisplayName), info.Icon, new string(info.TypeName));
                        info.Icon = 0;
                        return visual;
                    }
                }
            }
            finally { if (info.Icon != 0) Win32.DestroyIcon(info.Icon); }

            // An overlay provider can fail even when the item's base image is available.
            if (!indexed && GetFileInfo(pidl, 0, out var basic, (uint)sizeof(FileInfo), ItemInfoFlags | SystemIconIndex) != 0)
            {
                nint icon = loadIcon(basic.IconIndex);
                if (icon != 0) return new(new string(basic.DisplayName), icon, new string(basic.TypeName));
            }
            if (GetFileInfo(pidl, 0, out var plain, (uint)sizeof(FileInfo), ItemInfoFlags | IconFlag) != 0 && plain.Icon != 0)
                return new(new string(plain.DisplayName), plain.Icon, new string(plain.TypeName));
            if (plain.Icon != 0) Win32.DestroyIcon(plain.Icon);
            throw new InvalidOperationException($"无法获取桌面项目图标。{parsingName}（系统图像列表及普通图标均不可用）");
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
        int bestWidth = 0;
        try
        {
            foreach ((int list, nint images, int width) in loader.GetImageLists())
            {
                int score = Math.Abs(target - width) * (width < target ? 2 : 1);
                // A full jumbo image is a better source for a large zoom. Some legacy
                // icons are small pictures in the corner of a transparent jumbo frame.
                bool jumbo = list == 4;
                if (jumbo && bestWidth >= target) continue;
                if (score >= bestScore && !jumbo) continue;
                nint icon = ExtractImageListIcon(images, index);
                if (icon == 0) continue;
                if (jumbo && !loader.ReadJumbo(icon, width))
                {
                    Win32.DestroyIcon(icon);
                    continue;
                }
                if (best != 0) Win32.DestroyIcon(best);
                best = icon;
                bestScore = score;
                bestWidth = width;
                if (score == 0) break;
            }
            nint result = best;
            best = 0;
            return result;
        }
        finally { if (best != 0) Win32.DestroyIcon(best); }
    }

    private static nint ExtractImageListIcon(nint images, int index) =>
        ImageList_GetIcon(images, index & ImageIndexMask, 1u | (((uint)index >> 24) << 8));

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
        try { InvokeIdList(pidl, owner, properties); }
        finally { NativeMethods.CoTaskMemFree(pidl); }
    }

    public static void Invoke(string parsingName, ReadOnlyMemory<byte> absoluteIdList, nint owner, bool properties)
    {
        if (absoluteIdList.IsEmpty)
        {
            Invoke(parsingName, owner, properties);
            return;
        }
        fixed (byte* pidl = absoluteIdList.Span)
            InvokeIdList((nint)pidl, owner, properties);
    }

    private static void InvokeIdList(nint pidl, nint owner, bool properties)
    {
        const int errorCancelled = 1223;
        const uint seeMaskIdList = 0x4;
        const uint seeMaskInvokeIdList = 0xC;
        const uint seeMaskFlagNoUi = 0x400;
        fixed (char* verb = properties ? "properties" : null)
        {
            var info = new ExecuteInfo
            {
                Size = (uint)sizeof(ExecuteInfo),
                // Let the Shell offer its native repair or removal dialog for broken shortcuts.
                Mask = properties ? seeMaskInvokeIdList | seeMaskFlagNoUi : seeMaskIdList,
                Owner = owner, Verb = verb, IdList = pidl, Show = 1,
            };
            if (ShellExecuteEx(ref info) == 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error != errorCancelled) throw new Win32Exception(error);
            }
        }
    }
}
