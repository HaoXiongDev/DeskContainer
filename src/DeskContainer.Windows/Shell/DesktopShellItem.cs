using System.ComponentModel;
using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public sealed class DesktopItemVisual : SafeHandle
{
    public string DisplayName { get; }
    public nint Icon => DangerousGetHandle();
    public override bool IsInvalid => handle == 0;

    internal DesktopItemVisual(string displayName, nint icon) : base(0, ownsHandle: true)
    {
        DisplayName = displayName;
        SetHandle(icon);
    }

    protected override bool ReleaseHandle() => Win32.DestroyIcon(handle) != 0;
}

public static unsafe partial class DesktopShellItem
{
    private static readonly Guid ImageListId = new("46EB5926-582E-4017-9FDF-E8998DAA0950");
    private const uint FileVisualFlags = 0x008 | 0x100 | 0x200 | 0x020 | 0x040; // PIDL, icon, name, and overlays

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
    private static partial int ParseDisplayName(string name, nint binding, out nint pidl, uint attributes, out uint actual);

    [LibraryImport("shell32.dll", EntryPoint = "SHGetFileInfoW")]
    private static partial nint GetFileInfo(nint pidl, uint attributes, out FileInfo info, uint size, uint flags);

    [LibraryImport("shell32.dll")]
    private static partial int SHGetImageList(int size, in Guid interfaceId, out nint images);

    [LibraryImport("comctl32.dll")]
    private static partial nint ImageList_GetIcon(nint images, int index, uint flags);

    public static DesktopItemVisual LoadVisual(string parsingName) => LoadVisual(parsingName, 48);

    public static DesktopItemVisual LoadVisual(string parsingName, double iconSizeDip)
    {
        int hr = ParseDisplayName(parsingName, 0, out nint pidl, 0, out _);
        if (hr < 0) throw new DesktopShellException("SHParseDisplayName", hr);
        try
        {
            if (GetFileInfo(pidl, 0, out var info, (uint)sizeof(FileInfo), FileVisualFlags) == 0 || info.Icon == 0)
                throw new InvalidOperationException("无法获取桌面项目图标。" + parsingName);
            string displayName = new(info.DisplayName);
            nint icon = LoadSizedIcon(info.IconIndex, iconSizeDip);
            if (icon == 0) return new(displayName, info.Icon);

            Win32.DestroyIcon(info.Icon);
            return new(displayName, icon);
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
            int index = shellIconIndex & 0x00FFFFFF;
            uint overlay = (uint)shellIconIndex >> 24;
            const uint Transparent = 1;
            return ImageList_GetIcon(images, index, Transparent | (overlay << 8));
        }
        finally { ComVtbl.Release(images); }
    }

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
