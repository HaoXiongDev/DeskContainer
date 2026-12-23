using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

[GeneratedComInterface]
[Guid("000214E4-0000-0000-C000-000000000046")]
internal unsafe partial interface IShellContextMenu
{
    [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
    [PreserveSig] int InvokeCommand(in ShellMenuCommand command);
    [PreserveSig] int GetCommandString(nuint offset, uint flags, nint reserved, char* text, uint capacity);
}

[GeneratedComInterface]
[Guid("000214F4-0000-0000-C000-000000000046")]
internal partial interface IShellContextMenu2 : IShellContextMenu
{
    [PreserveSig] int HandleMenuMsg(uint message, nuint wp, nint lp);
}

[GeneratedComInterface]
[Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719")]
internal partial interface IShellContextMenu3 : IShellContextMenu2
{
    [PreserveSig] int HandleMenuMsg2(uint message, nuint wp, nint lp, out nint result);
}

[StructLayout(LayoutKind.Sequential)]
internal struct ShellMenuCommand
{
    public uint Size, Mask;
    public nint Owner, Verb, Parameters, Directory;
    public int Show;
    public uint HotKey;
    public nint Icon, Title, VerbW, ParametersW, DirectoryW, TitleW;
    public Win32.Point Location;
}

public sealed unsafe partial class DesktopShellMenu : IDisposable
{
    private const uint First = 1, Last = 0x6FFF;
    private const uint ShellMenuFlags = 0x00000080; // CMF_ITEMMENU
    internal static readonly Guid InterfaceId = typeof(IShellContextMenu).GUID;
    private readonly IShellContextMenu _context;
    private readonly bool _background;
    public bool UsesDesktopView => _background && _createBitmapSource is not null;

    internal DesktopShellMenu(nint context, bool background, Func<DesktopShellMenu?>? createBitmapSource = null)
    {
        _context = UniqueComInterfaceMarshaller<IShellContextMenu>.ConvertToManaged((void*)context)!;
        _background = background;
        _createBitmapSource = createBitmapSource;
    }

    public void Populate(nint menu, bool extended = false, bool allowRename = false)
    {
        uint flags = _background ? 0u : ShellMenuFlags;
        if (allowRename && !_background) flags |= 0x10; // CMF_CANRENAME
        if (extended) flags |= 0x100; // CMF_EXTENDEDVERBS
        int hr = _context.QueryContextMenu(menu, 0, First, Last, flags);
        if (hr < 0 || GetMenuItemCount(menu) <= 0)
            throw new DesktopShellException("IContextMenu::QueryContextMenu", hr < 0 ? hr : NativeMethods.E_FAIL);

        AttachLocalBitmaps(menu, extended, allowRename);
    }

    public nint? Forward(uint message, nuint wp, nint lp)
    {
        nint? result = ForwardCore(message, wp, lp);
        if (message == 0x0117) RefreshLocalSubmenu((nint)wp, lp);
        return result;
    }

    private nint? ForwardCore(uint message, nuint wp, nint lp)
    {
        if (message is not (0x0117 or 0x002B or 0x002C or 0x0120)) return null;
        if (message is (0x002B or 0x002C) && wp != 0) return null;
        if (_context is IShellContextMenu3 menu3)
        {
            if (menu3.HandleMenuMsg2(message, wp, lp, out nint result) == 0)
                return message is 0x002B or 0x002C ? 1 : result;
        }
        if (message != 0x0120 && _context is IShellContextMenu2 menu2 &&
            menu2.HandleMenuMsg(message, wp, lp) == 0)
            return message is 0x002B or 0x002C ? 1 : 0;
        return null;
    }

    public string? ReadVerb(uint command)
    {
        if (command is < First or > Last) return null;
        Span<char> text = stackalloc char[128];
        text.Clear();
        fixed (char* buffer = text)
        {
            // GCS_VERBW; some extensions only implement GCS_VERBA.
            int hr = _context.GetCommandString(command - First, 4, 0, buffer, (uint)text.Length);
            if (hr == 0 && buffer[0] != 0)
            {
                int end = text.IndexOf('\0');
                return new string(text[..(end < 0 ? text.Length : end)]);
            }
            text.Clear();
            hr = _context.GetCommandString(command - First, 0, 0, buffer, (uint)text.Length);
            if (hr != 0 || *(byte*)buffer == 0) return null;
            return Marshal.PtrToStringAnsi((nint)buffer);
        }
    }

    public void Invoke(uint command, nint owner, Win32.Point point)
    {
        if (command is < First or > Last) throw new ArgumentOutOfRangeException(nameof(command));
        bool launch = ReadVerb(command)?.ToLowerInvariant() is "open" or "runas";
        InvokeCore(owner, (nint)(command - First), (nint)(command - First), point, suppressErrorUi: launch);
    }

    public void InvokeVerb(string verb, nint owner)
    {
        nint ansi = Marshal.StringToCoTaskMemAnsi(verb);
        try
        {
            fixed (char* unicode = verb)
                InvokeCore(owner, ansi, (nint)unicode, null);
        }
        finally { Marshal.FreeCoTaskMem(ansi); }
    }

    private void InvokeCore(nint owner, nint verb, nint verbW, Win32.Point? point, bool suppressErrorUi = false)
    {
        const uint unicode = 0x4000, pointInvoke = 0x20000000, noErrorUi = 0x400;
        var command = new ShellMenuCommand
        {
            Size = (uint)sizeof(ShellMenuCommand),
            Mask = unicode | (point.HasValue ? pointInvoke : 0u) | (suppressErrorUi ? noErrorUi : 0u),
            Owner = owner,
            Verb = verb,
            VerbW = verbW,
            Show = 1,
            Location = point.GetValueOrDefault(),
        };
        int hr = _context.InvokeCommand(in command);
        if (hr < 0 && hr != unchecked((int)0x800704C7))
            throw new DesktopShellException("IContextMenu::InvokeCommand", hr);
    }

    public bool IsRename(nint menu, uint command)
    {
        if (string.Equals(ReadVerb(command), "rename", StringComparison.OrdinalIgnoreCase)) return true;
        // Some Shell views omit canonical verbs.
        for (int i = 0; i < GetMenuItemCount(menu); i++)
            if (GetMenuItemID(menu, i) == command)
                return NormalizedLabel(menu, i) is "Rename" or "重命名" or "重新命名";
        return false;
    }

    public bool IsPaste(nint menu, uint command)
    {
        if (string.Equals(ReadVerb(command), "paste", StringComparison.OrdinalIgnoreCase)) return true;
        for (int i = 0; i < GetMenuItemCount(menu); i++)
            if (GetMenuItemID(menu, i) == command)
                return NormalizedLabel(menu, i) is "Paste" or "粘贴" or "貼上";
        return false;
    }

    public bool TryInvokeUndo(nint owner)
    {
        if (!UsesDesktopView) return false;
        nint menu = Win32.CreatePopupMenu();
        if (menu == 0) return false;
        try
        {
            Populate(menu);
            uint command = FindUndo(menu);
            if (command == 0) return false;
            InvokeCore(owner, (nint)(command - First), (nint)(command - First), null);
            return true;
        }
        finally { Win32.DestroyMenu(menu); }
    }

    internal uint FindUndo(nint menu)
    {
        // The desktop view can omit canonical verbs. Match the Shell accelerator, never a fixed ID.
        for (int i = 0; i < GetMenuItemCount(menu); i++)
        {
            uint id = GetMenuItemID(menu, i);
            if (id is < First or > Last) continue;
            if (!Label(menu, i).EndsWith("\tCtrl+Z", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ReadVerb(id), "undo", StringComparison.OrdinalIgnoreCase)) continue;
            var info = new MenuItemInfo { Size = (uint)sizeof(MenuItemInfo), Mask = 1 }; // MIIM_STATE
            if (GetMenuItemInfo(menu, (uint)i, 1, ref info) != 0 && (info.State & 3) == 0) return id;
        }
        return 0;
    }

    public void RemoveLayoutCommands(nint menu)
    {
        for (int i = GetMenuItemCount(menu) - 1; i >= 0; i--)
        {
            string label = NormalizedLabel(menu, i);
            uint id = GetMenuItemID(menu, i);
            string? verb = ReadVerb(id);
            nint submenu = GetSubMenu(menu, i);
            if (IsLayoutVerb(verb) || submenu != 0 && IsLayoutSubmenu(submenu) ||
                label is "View" or "Sort by" or "Refresh" or "查看" or "檢視" or "排序方式" or "排列方式" or "刷新" or "重新整理")
                DeleteMenu(menu, (uint)i, 0x400); // MF_BYPOSITION
        }
        for (int i = GetMenuItemCount(menu) - 1; i >= 0; i--)
        {
            if (IsSeparator(i) && (i == 0 || i == GetMenuItemCount(menu) - 1 || IsSeparator(i - 1)))
                DeleteMenu(menu, (uint)i, 0x400);
        }

        bool IsSeparator(int position)
        {
            var info = new MenuItemInfo { Size = (uint)sizeof(MenuItemInfo), Mask = 0x100 }; // MIIM_FTYPE
            return GetMenuItemInfo(menu, (uint)position, 1, ref info) != 0 && (info.Type & 0x800) != 0;
        }

        bool IsLayoutSubmenu(nint submenu) => Enumerable.Range(0, Math.Max(0, GetMenuItemCount(submenu)))
            .Any(index => IsLayoutVerb(ReadVerb(GetMenuItemID(submenu, index))));

        static bool IsLayoutVerb(string? verb) => verb?.ToLowerInvariant() is "view" or "sortby" or "arrange" or
            "align" or "autoarrange" or "refresh" or "showdesktopicons" or "actualsize" or "largeicons" or "smallicons";
    }

    public bool IsNewItem(nint menu, uint command)
    {
        if (ReadVerb(command)?.ToLowerInvariant() is "newfolder" or "newshortcut") return true;
        for (int index = 0; index < GetMenuItemCount(menu); index++)
        {
            if (NormalizedLabel(menu, index) is not ("New" or "新建" or "新增")) continue;
            nint submenu = GetSubMenu(menu, index);
            if (submenu == 0) continue;
            for (int item = 0; item < GetMenuItemCount(submenu); item++)
                if (GetMenuItemID(submenu, item) == command) return true;
        }
        return false;
    }

    private static string NormalizedLabel(nint menu, int index) =>
        Label(menu, index).Replace("&", "").Split('(', '\t')[0].Trim();

    private static string Label(nint menu, int index)
    {
        char* text = stackalloc char[256];
        int copied = GetMenuString(menu, (uint)index, text, 256, 0x400);
        return new string(text, 0, copied);
    }

    public void Dispose()
    {
        if (_bitmapMenu != 0) Win32.DestroyMenu(_bitmapMenu);
        _bitmapMenu = 0;
        _bitmapSource?.Dispose();
        ComRelease.FinalRelease(_context);
    }

    [LibraryImport("user32.dll")] private static partial int GetMenuItemCount(nint menu);
    [LibraryImport("user32.dll")] private static partial uint GetMenuItemID(nint menu, int index);
    [LibraryImport("user32.dll")] private static partial nint GetSubMenu(nint menu, int index);
    [LibraryImport("user32.dll")] private static partial int DeleteMenu(nint menu, uint item, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "GetMenuStringW")]
    private static partial int GetMenuString(nint menu, uint item, char* text, int capacity, uint flags);
}
